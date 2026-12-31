using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Client;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Hosting;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Readiness;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Api.Staff;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Email;
using Herberger.Platform.Persistence;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Processing;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

if (args is ["initialize", ..])
{
    return await InitializeCommand.RunAsync(args[1..]).ConfigureAwait(false);
}

if (args is ["supervise-initialize", ..])
{
    return await InitializeSupervisor.RunAsync(args[1..]).ConfigureAwait(false);
}

try
{
    await using var app = PlatformHost.Build(args);
    _ = app.Services.GetRequiredService<IOptions<HerbergerOptions>>().Value;
    _ = app.Services.GetRequiredService<IOptions<SmtpOptions>>().Value;
    if (StartupMarker.GetDirectory(app.Configuration, app.Environment) is { } directory)
    {
        var startupId = Guid.NewGuid().ToString("N");
        try
        {
            StartupMarker.WriteAtomically(Path.Combine(directory, StartupMarker.StartupFile), startupId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PlatformStartupException($"The Platform could not announce its startup in {StartupMarker.DirectorySetting}. Check the shared volume.");
        }

        app.Configuration["Herberger:Bootstrap:StartupId"] = startupId;
    }

    await app.RunAsync().ConfigureAwait(false);
    return 0;
}
catch (Exception ex) when (ex is PlatformStartupException or OptionsValidationException)
{
    await Console.Error.WriteLineAsync($"Startup failed: {ex.Message}").ConfigureAwait(false);
    return 1;
}

/// <summary>The composition root.</summary>
public partial class Program;

internal static class PlatformHost
{
    /// <summary>Builds the Platform. <paramref name="forInitialize"/> skips transport setup, which initialization doesn't use.</summary>
    public static WebApplication Build(string[] args, bool forInitialize = false)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddPlatformSecrets(requireFiles: !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"));
        ConfigureServices(builder);
        builder.AddServiceDefaults();
        var herberger = builder.Configuration.GetSection(HerbergerOptions.Section).Get<HerbergerOptions>() ?? new HerbergerOptions();
        if (!forInitialize)
        {
            builder.ConfigurePlatformTransport(herberger);
        }

        var app = builder.Build();
        Configure(app, herberger);
        return app;
    }

    private static void ConfigureServices(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        SecretsConfiguration.EnsureRequiredSecrets(configuration);

        var herberger = configuration.GetSection(HerbergerOptions.Section).Get<HerbergerOptions>() ?? new HerbergerOptions();
        services.AddOptions<HerbergerOptions>().Bind(configuration.GetSection(HerbergerOptions.Section))
            .Validate(o => HerbergerOptions.IsHttpsOrigin(o.PublicBaseUrl),
                "Herberger:PublicBaseUrl must be an absolute HTTPS origin with no path, credentials, query or fragment.")
            .Validate(o => !o.ReverseProxy.Trusted || System.Net.IPAddress.TryParse(o.ReverseProxy.TrustedPeer, out _),
                "Herberger:ReverseProxy:TrustedPeer must be one IP address in trusted reverse-proxy mode.")
            .ValidateOnStart();

        var clock = builder.Environment.IsEnvironment("Testing") && configuration.GetValue<DateTimeOffset?>("Herberger:Testing:UtcNow") is { } now
            ? new FixedUtcTimeProvider(now)
            : TimeProvider.System;
        services.TryAddSingleton(clock);
        services.AddPlatformSecurityHeaders();
        var redactor = new SecretRedactor(SecretsConfiguration.SecretValues(configuration));
        services.AddSingleton(redactor);
        builder.Logging.ClearProviders();
        builder.Logging.AddOpenTelemetry(o => o.AddProcessor(new RedactingLogProcessor(redactor)));
        services.AddOpenTelemetry()
            .WithMetrics(o => o.AddMeter(InitializeCommand.MeterName))
            .WithTracing(o => o.AddProcessor(new RedactingTraceProcessor(redactor)));
        builder.Logging.AddConsole(o => o.FormatterName = RedactingConsoleFormatter.Name)
            .AddConsoleFormatter<RedactingConsoleFormatter, SimpleConsoleFormatterOptions>();

        var connectionString = SecretsConfiguration.GetConnectionString(configuration, herberger.Database);
        services.AddPlatformPersistence(connectionString);
        services.AddPlatformStorage(configuration);
        services.AddPlatformEmail(configuration);
        services.AddPlatformProcessing(configuration, connectionString);
        services.AddHostedService<ReadinessWatcher>();
        services.AddSingleton<StartupReconciler>();
        services.AddHostedService(sp => sp.GetRequiredService<StartupReconciler>());
        services.AddScoped<UploadSessionService>();
        services.AddSingleton<AbandonedUploadCleanup>();
        services.AddHostedService(sp => sp.GetRequiredService<AbandonedUploadCleanup>());
        services.AddHttpForwarder();
        services.AddSingleton<MediaReadForwarder>();

        services.AddDataProtection().SetApplicationName("herberger-platform");
        services.AddOptions<KeyManagementOptions>()
            .Configure<IXmlRepository>((o, repository) => o.XmlRepository = repository);

        services.AddIdentityCore<Member>(o =>
            {
                o.User.RequireUniqueEmail = true;
                // Length over composition rules (NIST SP 800-63B): at least 12 characters, any characters.
                o.Password.RequiredLength = 12;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireDigit = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireLowercase = false;
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddUserStore<MemberUserStore>();

        services.AddAuthentication()
            .AddManagementCookie()
            .AddClientBearer()
            .AddStaffCredentials();
        services.AddScoped<IAuthorizationHandler, MemberValidationHandler>();
        services.AddAuthorizationBuilder().AddPlatformPolicies();
        services.AddSingleton<AccessDenialRecorder>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, DenialResultHandler>();
        services.AddHostedService<AccessDenialPurgeService>();

        services.AddSingleton<MemberTokenService>();
        services.TryAddSingleton<IReadinessProbe, DependencyReadinessProbe>();
        services.AddSingleton<ReadinessGate>();

        services.AddExceptionHandler<DependencyFailureHandler>();
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemMapping.Customize);
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull);
        services.AddPlatformOpenApi();
    }

    private sealed class FixedUtcTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private static void Configure(WebApplication app, HerbergerOptions herberger)
    {
        app.UsePlatformTransport(herberger);
        app.UseExceptionHandler();
        app.UseStatusCodePages(async status =>
        {
            var context = status.HttpContext;
            if (!HttpMethods.IsHead(context.Request.Method))
            {
                var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = context.Response.StatusCode };
                ProblemMapping.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
                await new PlatformProblemResult(problem).ExecuteAsync(context).ConfigureAwait(false);
            }
        });
        app.UsePlatformSecurityHeaders();
        app.UseMiddleware<ReadinessMiddleware>();
        app.UseManagementUi();
        app.Use(ApiRoutes.CheckCredentialPrefixAsync);
        app.UseAuthentication();
        app.UseMiddleware<StaffAttemptRequests>();
        app.UseAuthorization();
        app.Use(ApiRoutes.RequireJsonContentTypeAsync);
        app.Use(ApiRoutes.HandleUnmatchedApiAsync);

        app.MapDefaultEndpoints();
        app.MapReadiness();
        app.MapOpenApi("/openapi/{documentName}.json");
        var management = app.MapManagementApi();
        management.MapManagementAuth();
        management.MapGroup(string.Empty)
            .RequireAuthorization(Policies.Administrator)
            .RequireManagementAntiforgery()
            .MapMembers()
            .MapTeams()
            .MapEmailDeliveries()
            .MapAccessDenials()
            .MapMe()
            .MapMedia()
            .MapStaffManagers()
            .MapAnalyses();
        var client = app.MapClientApi();
        client.MapClientAuth();
        client.MapGroup(string.Empty)
            .RequireAuthorization(Policies.Coach)
            .MapClientMe()
            .MapClientTeamsMatches()
            .MapClientVideos()
            .MapClientAnalyses();
        app.MapStaffManagerApi().MapManagerEndpoints();
        app.MapStaffJobApi().MapJobEndpoints();
        app.MapManagementUiFallback();
    }
}
