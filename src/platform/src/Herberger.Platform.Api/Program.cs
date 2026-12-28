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
    return await Herberger.Platform.Api.Initialization.InitializeCommand.RunAsync(args[1..]).ConfigureAwait(false);
}

try
{
    var app = PlatformHost.Build(args);
    InitializationStatusFile.StartPlatform();
    await app.RunAsync().ConfigureAwait(false);
    return 0;
}
catch (PlatformStartupException ex)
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
        builder.Configuration.AddPlatformSecrets(builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"));
        var redactor = new SecretRedactor(SecretsConfiguration.SecretValues(builder.Configuration));
        builder.Services.AddSingleton(redactor);
        // YARP logs the complete request destination and raw transport exceptions. MediaReadForwarder logs safe outcomes instead.
        builder.Logging.AddFilter("Yarp.ReverseProxy.Forwarder.HttpForwarder", LogLevel.None);
        builder.Logging.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.AddProcessor(new TelemetryLogRedaction(redactor));
        });
        builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(new TelemetryTraceRedaction(redactor)));
        builder.AddServiceDefaults();
        ConfigureServices(builder, forInitialize);
        var herberger = builder.Configuration.GetSection(HerbergerOptions.Section).Get<HerbergerOptions>() ?? new HerbergerOptions();
        if (!forInitialize)
        {
            builder.ConfigurePlatformTransport(herberger);
        }

        var app = builder.Build();
        Configure(app, herberger);
        return app;
    }

    private static void ConfigureServices(WebApplicationBuilder builder, bool forInitialize)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        SecretsConfiguration.EnsureRequiredSecrets(configuration);
        if (!forInitialize && !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing") &&
            !string.IsNullOrWhiteSpace(configuration["Herberger:Smtp:UserName"]) &&
            string.IsNullOrEmpty(configuration[SecretsConfiguration.SmtpPassword]))
        {
            throw new PlatformStartupException($"The secret '{SecretsConfiguration.SmtpPassword}' is required when the mail relay needs authentication.");
        }

        var section = configuration.GetSection(HerbergerOptions.Section);
        // Validate before binding so URI conversion errors can't expose the configured value.
        if (!HerbergerOptions.ValidPublicBaseUrl(section[nameof(HerbergerOptions.PublicBaseUrl)]))
        {
            throw new PlatformStartupException(
                "Herberger:PublicBaseUrl must be an absolute HTTPS URL at the host root without credentials, a query, or a fragment; for example https://club.example.org.");
        }

        var herberger = section.Get<HerbergerOptions>() ?? new HerbergerOptions();
        services.AddOptions<HerbergerOptions>().Bind(section)
            .Validate(o => HerbergerOptions.ValidJobResources(o.Jobs.Detection), "Herberger:Jobs:Detection CPU cores and memory must be positive.")
            .Validate(o => HerbergerOptions.ValidJobResources(o.Jobs.Render), "Herberger:Jobs:Render CPU cores and memory must be positive.")
            .ValidateOnStart();
        services.AddSingleton(sp => Options.Create(sp.GetRequiredService<IOptions<HerbergerOptions>>().Value.Jobs));

        services.TryAddSingleton(TimeProvider.System);
        services.AddPlatformSecurityHeaders();
        builder.Logging.AddConsole(o => o.FormatterName = RedactingConsoleFormatter.Name)
            .AddConsoleFormatter<RedactingConsoleFormatter, SimpleConsoleFormatterOptions>();

        var connectionString = SecretsConfiguration.GetConnectionString(configuration, herberger.Database);
        services.AddPlatformPersistence(connectionString);
        services.AddPlatformStorage(configuration);
        services.AddPlatformEmail(configuration);
        services.AddPlatformProcessing(configuration, connectionString);
        services.AddHostedService<ReadinessWatcher>();
        services.AddHostedService<StartupReconciler>();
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
        services.AddScoped<MemberSignIn>();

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
        services.AddSingleton<IProblemDetailsWriter, HeadProblemDetailsWriter>();
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemMapping.Customize);
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull);
        services.AddEndpointsApiExplorer();
    }

    private static void Configure(WebApplication app, HerbergerOptions herberger)
    {
        app.UsePlatformTransport(herberger);
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UsePlatformSecurityHeaders();
        app.UseMiddleware<ReadinessMiddleware>();
        app.UseManagementUi();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapDefaultEndpoints();
        app.MapReadiness();
        app.MapPlatformOpenApi();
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
