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
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

if (args is ["supervise-initialization"])
{
    return await InitializationSupervisor.RunAsync().ConfigureAwait(false);
}

if (args is ["initialize", ..])
{
    return await InitializeCommand.RunAsync(args[1..]).ConfigureAwait(false);
}

try
{
    var app = PlatformHost.Build(args);
    await app.RunAsync().ConfigureAwait(false);
    return 0;
}
catch (Exception ex) when (ex is PlatformStartupException or Microsoft.Extensions.Options.OptionsValidationException)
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
        builder.Configuration.AddPlatformSecrets(filesOnly: !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"));
        ConfigureServices(builder);
        builder.AddServiceDefaults();
        var herberger = builder.Configuration.GetSection(HerbergerOptions.Section).Get<HerbergerOptions>() ?? new HerbergerOptions();
        string? bootstrapDirectory = null;
        string? startupId = null;
        if (!forInitialize)
        {
            builder.ConfigurePlatformTransport(herberger);
            if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
            {
                bootstrapDirectory = builder.Configuration[BootstrapFiles.DirectoryKey];
                startupId = Guid.NewGuid().ToString("N");
                builder.Configuration[BootstrapFiles.StartupIdKey] = startupId;
            }
        }

        var app = builder.Build();
        if (startupId is not null)
        {
            _ = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HerbergerOptions>>().Value;
            _ = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmtpOptions>>().Value;
            if (string.IsNullOrWhiteSpace(bootstrapDirectory))
            {
                throw new PlatformStartupException("Herberger__Bootstrap__Directory is required on deployed stamps.");
            }

            BootstrapFiles.Write(bootstrapDirectory, BootstrapFiles.Request, new StartupRequest(startupId));
        }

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
            .Validate(o => HerbergerOptions.IsHttpsOrigin(o.PublicBaseUrl), "Herberger:PublicBaseUrl must be an absolute HTTPS origin without a path, credentials, query, or fragment.")
            .Validate(o => !o.ReverseProxy.Trusted || o.ReverseProxy.GetTrustedPeer() is not null,
                "Herberger:ReverseProxy:TrustedPeer must identify the immediate proxy by IP address.")
            .ValidateOnStart();

        var testTime = builder.Environment.IsEnvironment("Testing")
            ? configuration.GetValue<DateTimeOffset?>("Herberger:Testing:UtcNow")
            : null;
        services.TryAddSingleton(testTime is { } utcNow ? new FixedPlatformTime(utcNow) : TimeProvider.System);
        services.AddPlatformSecurityHeaders();
        var redactor = new SecretRedactor(SecretsConfiguration.SecretValues(configuration));
        services.AddSingleton(redactor);
        builder.Logging.AddConsole(o => o.FormatterName = RedactingConsoleFormatter.Name)
            .AddConsoleFormatter<RedactingConsoleFormatter, SimpleConsoleFormatterOptions>();
        services.Configure<OpenTelemetryLoggerOptions>(o => o.AddProcessor(new RedactLogProcessor(redactor)));
        services.AddOpenTelemetry().WithTracing(o => o.AddProcessor(new RedactTraceProcessor(redactor)));

        var connectionString = SecretsConfiguration.GetConnectionString(configuration, herberger.Database);
        services.AddPlatformPersistence(connectionString);
        services.AddPlatformStorage(configuration);
        services.AddPlatformEmail(configuration);
        services.AddSingleton<IProcessingNotifications, ProcessingEmailNotifications>();
        services.AddPlatformProcessing(configuration, connectionString);
        services.AddSingleton<StartupReconciler>();
        services.AddHostedService(sp => sp.GetRequiredService<StartupReconciler>());
        services.AddHostedService<ReadinessWatcher>();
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

    private sealed class FixedPlatformTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static void Configure(WebApplication app, HerbergerOptions herberger)
    {
        app.UsePlatformTransport(herberger);
        app.Use(async (context, next) =>
        {
            if (HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.Body = Stream.Null;
            }

            await next(context).ConfigureAwait(false);
        });
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UsePlatformSecurityHeaders();
        app.UseMiddleware<ReadinessMiddleware>();
        app.UseManagementUi();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(ApiRoutes.RequireJsonContentType);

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
        app.MapApiFallbacks();
        app.MapManagementUiFallback();
    }
}
