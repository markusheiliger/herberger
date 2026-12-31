using System.Diagnostics;
using System.Diagnostics.Metrics;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Herberger.Platform.Api.Initialization;

/// <summary>The outcome of initialization: exit code 0, or the step that failed and why.</summary>
public sealed record InitializeResult(int ExitCode, string? FailedStep, string? Message)
{
    public static InitializeResult Success { get; } = new(0, null, null);
}

/// <summary>
/// The one-shot <c>initialize</c> command (contracts/operations.md): validate configuration and secrets, apply
/// migrations, ensure the private bucket, ensure the club and the first administrator's invitation, then exit 0.
/// Running it again on an up-to-date stamp changes nothing (FR-035, FR-036).
/// </summary>
public static partial class InitializeCommand
{
    public const string ConfigurationStep = "configuration";
    public const string MigrationsStep = "migrations";
    public const string ObjectStoreStep = "object-store";
    public const string ClubStep = "club";
    internal const string MeterName = "Herberger.Platform.Initialization";
    private static readonly Meter _meter = new(MeterName);
    private static readonly Counter<long> _attempts = _meter.CreateCounter<long>("herberger.initialize.attempts");

    /// <summary>Runs initialization as a process: builds the host, runs every step and returns the exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        WebApplication app;
        try
        {
            app = PlatformHost.Build(args, forInitialize: true);
        }
        catch (Exception ex) when (ex is PlatformStartupException or OptionsValidationException)
        {
            return await ReportFailureAsync(new InitializeResult(1, ConfigurationStep, ex.Message)).ConfigureAwait(false);
        }

        await using (app.ConfigureAwait(false))
        {
            _ = app.Services.GetRequiredService<TracerProvider>();
            _ = app.Services.GetRequiredService<MeterProvider>();
            using var source = new ActivitySource(app.Environment.ApplicationName);
            using var activity = source.StartActivity("initialize");
            var result = await RunStepsAsync(app.Services, CancellationToken.None).ConfigureAwait(false);
            _attempts.Add(1, new KeyValuePair<string, object?>("outcome", result.ExitCode == 0 ? "succeeded" : "failed"));
            if (result.ExitCode != 0)
            {
                activity?.SetStatus(ActivityStatusCode.Error, result.FailedStep);
                var redactor = app.Services.GetRequiredService<SecretRedactor>();
                return await ReportFailureAsync(result with { Message = redactor.Redact(result.Message!) }).ConfigureAwait(false);
            }

            return result.ExitCode;
        }
    }

    internal static bool IsStep(string? step) => step is ConfigurationStep or MigrationsStep or ObjectStoreStep or ClubStep;

    private static async Task<int> ReportFailureAsync(InitializeResult result)
    {
        await Console.Error.WriteLineAsync($"Initialization failed at step '{result.FailedStep}': {result.Message}").ConfigureAwait(false);
        if (Environment.GetEnvironmentVariable(StartupMarker.FailureFileVariable) is { Length: > 0 } path)
        {
            StartupMarker.WriteAtomically(path, result.FailedStep!);
        }

        return result.ExitCode;
    }

    public static async Task<InitializeResult> RunStepsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InitializeCommand).FullName!);
        HerbergerOptions options;
        try
        {
            options = services.GetRequiredService<IOptions<HerbergerOptions>>().Value;
            _ = services.GetRequiredService<IOptions<SmtpOptions>>().Value;
            _ = services.GetRequiredService<IOptions<ObjectStoreOptions>>().Value;
        }
        catch (OptionsValidationException ex)
        {
            return Fail(logger, ConfigurationStep, string.Join(" ", ex.Failures));
        }

        LogStep(logger, ConfigurationStep);

        try
        {
            var migrations = services.GetRequiredService<MigrationRunner>();
            migrations.MigrateUp();
            Processing.WorkflowStore.EnsureCreated(migrations.ConnectionString);
        }
        catch (Exception ex)
        {
            return Fail(logger, MigrationsStep, $"A migration failed and was rolled back: {Describe(ex)}");
        }

        LogStep(logger, MigrationsStep);

        try
        {
            await services.GetRequiredService<ObjectStore>().EnsurePrivateBucketAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(logger, ObjectStoreStep, $"The media bucket could not be created or made private: {Describe(ex)}");
        }

        LogStep(logger, ObjectStoreStep);

        try
        {
            await EnsureClubAsync(services, options.Club, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(logger, ClubStep, Describe(ex));
        }

        LogStep(logger, ClubStep);
        return InitializeResult.Success;
    }

    private static Task EnsureClubAsync(IServiceProvider services, ClubOptions club, CancellationToken cancellationToken)
    {
        var time = services.GetRequiredService<TimeProvider>();
        var tokens = services.GetRequiredService<MemberTokenService>();
        var outbox = services.GetRequiredService<EmailOutbox>();
        return services.GetRequiredService<PlatformDatabase>().WriteAsync(
            async session =>
            {
                if (!await new EnsureClubCommand(Ids.New(time), string.IsNullOrWhiteSpace(club.Name) ? null : club.Name.Trim(), time.GetUtcNow()).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    throw new PlatformStartupException("Herberger__Club__Name is required on first initialization.");
                }

                if (await AdministratorExistsAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(club.FirstAdministratorEmail))
                {
                    throw new PlatformStartupException("Herberger__Club__FirstAdministratorEmail is required on first initialization.");
                }

                var invited = Member.Invite(club.FirstAdministratorEmail, "Club administrator", isAdministrator: true, invitedBy: null, time);
                if (!invited.IsSuccess)
                {
                    throw new PlatformStartupException($"Herberger__Club__FirstAdministratorEmail is not valid: {invited.Error!.Message}");
                }

                var token = tokens.Create(MemberTokenPurpose.Invitation);
                var member = invited.Value!;
                if (await new CreateFirstAdministratorInvitationCommand(member, token.Id, token.Hash, token.ExpiresAt)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    await outbox.EnqueueAsync(
                        session,
                        EmailTemplate.Invitation,
                        member.Email,
                        new Dictionary<string, string?> { ["displayName"] = member.DisplayName, ["token"] = token.Token },
                        cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }

    private static async Task<bool> AdministratorExistsAsync(DbSession session, CancellationToken cancellationToken) =>
        await Dapper.SqlMapper.ExecuteScalarAsync<bool>(
            session.Connection,
            new Dapper.CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM app.member WHERE is_administrator AND status <> 'revoked')",
                transaction: session.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    private static InitializeResult Fail(ILogger logger, string step, string message)
    {
        LogStepFailed(logger, step, message);
        return new InitializeResult(1, step, message);
    }

    /// <summary>A failure description without connection strings or credentials.</summary>
    private static string Describe(Exception ex) => ex switch
    {
        Npgsql.PostgresException pg => $"PostgreSQL error {pg.SqlState}: {pg.MessageText}",
        Npgsql.NpgsqlException => "PostgreSQL could not be reached.",
        Amazon.S3.AmazonS3Exception s3 => $"The object store answered {(int)s3.StatusCode} {s3.ErrorCode}.",
        HttpRequestException or Amazon.Runtime.AmazonServiceException => "The object store could not be reached.",
        _ when ex.InnerException is not null => Describe(ex.InnerException),
        _ => ex.Message,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Initialization step {Step} succeeded")]
    private static partial void LogStep(ILogger logger, string step);

    [LoggerMessage(Level = LogLevel.Error, Message = "Initialization step {Step} failed: {Reason}")]
    private static partial void LogStepFailed(ILogger logger, string step, string reason);
}
