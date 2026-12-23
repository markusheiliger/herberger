using Herberger.Platform.Domain.Media;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        services.AddOptions<JobResourceDefaults>().Bind(configuration.GetSection("Herberger:Jobs"));
        services.AddSingleton<FfmpegSupervisor>();
        services.AddSingleton<MediaInspector>();
        services.AddSingleton<PlaybackScratch>();
        services.AddSingleton<MediaPreparer>();
        services.AddSingleton<ObjectDeletions>();
        services.AddHostedService<ObjectDeletionSweeper>();
        services.AddWorkflow(o =>
        {
            o.UsePostgreSQL(connectionString, canCreateDB: false, canMigrateDB: false, WorkflowSchema.Name);
            o.UsePollInterval(TimeSpan.FromSeconds(5));
        });
        services.AddTransient<InspectVideoStep>();
        services.AddTransient<FinishIntakeStep>();
        services.AddSingleton<MediaIntake>();
        services.AddTransient<CreateDetectionJobStep>();
        services.AddTransient<SettleJobStep>();
        services.AddSingleton<AnalysisRequests>();
        services.AddSingleton<JobCoordinator>();
        services.AddHostedService<ClaimExpiryService>();
        services.AddSingleton<StartupReconciler>();
        services.AddHostedService(sp => sp.GetRequiredService<StartupReconciler>());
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
