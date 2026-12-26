using Herberger.Platform.Domain.Media;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing;

public static class ProcessingServiceCollectionExtensions
{
    /// <summary>
    /// Embedded Workflow Core with PostgreSQL persistence in the <c>wfc</c> schema (research R7), plus the media
    /// tools. The workflow host is started separately, once the Platform is ready.
    /// </summary>
    public static IServiceCollection AddPlatformProcessing(this IServiceCollection services, IConfiguration configuration, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<MediaLimits>().Bind(configuration.GetSection("Herberger:Media"));
        services.AddSingleton<FfmpegSupervisor>();
        services.AddSingleton<IMediaProcessRunner>(s => s.GetRequiredService<FfmpegSupervisor>());
        services.AddHttpClient(MediaSourceRead.ClientName)
            .RemoveAllLoggers() // Requests include presigned URLs.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<MediaInspector>();
        services.AddSingleton<MediaPreparer>();
        services.AddHostedService<MediaScratchCleanup>();
        services.AddWorkflow(o =>
        {
            o.UsePostgreSQL(connectionString, canCreateDB: false, canMigrateDB: false, WorkflowSchema.Name);
            o.UsePollInterval(TimeSpan.FromSeconds(5));
        });
        services.Replace(ServiceDescriptor.Singleton<IWorkflowHost>(StartupReconciler.CreateWorkflowHost));
        services.AddTransient<InspectVideoStep>();
        services.AddTransient<FinishIntakeStep>();
        services.AddHostedService<MediaIntake>();
        services.AddTransient<CreateDetectionJobStep>();
        services.AddTransient<SettleJobStep>();
        services.AddSingleton<AnalysisRequests>();
        services.AddSingleton<JobCoordinator>();
        services.AddHostedService<ClaimExpiryService>();
        services.AddHostedService<WithdrawalWakeupService>();
        services.AddHostedService<MediaCleanupService>();
        return services;
    }

    /// <summary>Registers every workflow definition with the host.</summary>
    public static void RegisterPlatformWorkflows(this IWorkflowHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.Registry.IsRegistered(MediaIntakeWorkflow.Name, 1))
        {
            host.RegisterWorkflow<MediaIntakeWorkflow, MediaIntakeData>();
        }

        if (!host.Registry.IsRegistered(AnalysisWorkflow.Name, 1))
        {
            host.RegisterWorkflow<AnalysisWorkflow, AnalysisData>();
        }
    }
}
