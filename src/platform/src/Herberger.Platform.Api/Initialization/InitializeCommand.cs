using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Options;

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

    /// <summary>Runs initialization as a process: builds the host, runs every step and returns the exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var attempt = InitializationStatusFile.Start();
        WebApplication app;
        try
        {
            app = PlatformHost.Build(args, forInitialize: true);
        }
        catch (Exception ex) when (ex is PlatformStartupException or OptionsValidationException)
        {
            InitializationStatusFile.Finish(attempt, ConfigurationStep);
            await Console.Error.WriteLineAsync($"Initialization failed at step '{ConfigurationStep}': {ex.Message}").ConfigureAwait(false);
            return 1;
        }

        await using (app.ConfigureAwait(false))
        {
            var result = await RunStepsAsync(app.Services, CancellationToken.None).ConfigureAwait(false);
            InitializationStatusFile.Finish(attempt, result.FailedStep);
            if (result.ExitCode != 0)
            {
                var redactor = app.Services.GetRequiredService<SecretRedactor>();
                await Console.Error.WriteLineAsync(redactor.Redact($"Initialization failed at step '{result.FailedStep}': {result.Message}")).ConfigureAwait(false);
            }

            return result.ExitCode;
        }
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
            return await BootstrapFailedAsync(services, logger, ConfigurationStep, string.Join(" ", ex.Failures), cancellationToken)
                .ConfigureAwait(false);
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
        catch (TimeoutException)
        {
            return await BootstrapFailedAsync(services, logger, ObjectStoreStep,
                "The media bucket could not be created or made private before the storage deadline.", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await BootstrapFailedAsync(services, logger, ObjectStoreStep,
                $"The media bucket could not be created or made private: {Describe(ex)}", cancellationToken).ConfigureAwait(false);
        }

        LogStep(logger, ObjectStoreStep);

        try
        {
            await EnsureClubAsync(services, options.Club, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await BootstrapFailedAsync(services, logger, ClubStep, Describe(ex), cancellationToken).ConfigureAwait(false);
        }

        LogStep(logger, ClubStep);
        return InitializeResult.Success;
    }

    private static async Task<InitializeResult> BootstrapFailedAsync(
        IServiceProvider services, ILogger logger, string step, string reason, CancellationToken cancellationToken)
    {
        var failure = Fail(logger, step, reason);
        try
        {
            await services.GetRequiredService<PlatformDatabase>().WriteAsync(
                session => new RecordBootstrapFailureCommand(MigrationRunner.LatestVersion, step).ExecuteAsync(session, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            LogDiagnosticUnavailable(logger, step);
        }

        return failure;
    }

    private static async Task EnsureClubAsync(IServiceProvider services, ClubOptions club, CancellationToken cancellationToken)
    {
        var time = services.GetRequiredService<TimeProvider>();
        var tokens = services.GetRequiredService<MemberTokenService>();
        var outbox = services.GetRequiredService<EmailOutbox>();
        await services.GetRequiredService<PlatformDatabase>().WriteAsync(
            async session =>
            {
                if (!await new EnsureClubCommand(Ids.New(time), string.IsNullOrWhiteSpace(club.Name) ? null : club.Name.Trim(), time.GetUtcNow()).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    throw new PlatformStartupException("Herberger__Club__Name is required on first initialization.");
                }

                if (!await AdministratorExistsQuery.ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(club.FirstAdministratorEmail))
                    {
                        throw new PlatformStartupException("Herberger__Club__FirstAdministratorEmail is required on first initialization.");
                    }

                    await QueueFirstInvitationAsync(session, club.FirstAdministratorEmail, time, tokens, outbox, cancellationToken)
                        .ConfigureAwait(false);
                }

                await new CompleteInitializationCommand(MigrationRunner.LatestVersion).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task QueueFirstInvitationAsync(
        DbSession session, string email, TimeProvider time, MemberTokenService tokens, EmailOutbox outbox, CancellationToken cancellationToken)
    {
        var invited = Member.Invite(email, "Club administrator", isAdministrator: true, invitedBy: null, time);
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
    }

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not persist diagnostics for bootstrap step {Step}.")]
    private static partial void LogDiagnosticUnavailable(ILogger logger, string step);
}
