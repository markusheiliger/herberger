using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Recovery;

/// <summary>
/// Once the Platform is ready, starts embedded Workflow Core, which resumes every persisted workflow, then repairs
/// what a stop could have interrupted: analyses whose workflow was never recorded get one, and jobs that ended
/// without their workflow hearing about it are announced again (FR-027, FR-031, User Story 6). Repeating an
/// announcement is harmless because workflows re-read the job's stored state. With
/// <c>Herberger:Workflows:Enabled=false</c> (hosts without a database, such as contract tests) workflows are
/// registered and can be queued, but nothing runs them.
/// </summary>
public sealed partial class StartupReconciler(
    IWorkflowHost host,
    PlatformReadiness readiness,
    PlatformDatabase database,
    AnalysisRequests analyses,
    MediaIntake intake,
    IConfiguration configuration,
    ILogger<StartupReconciler> logger) : BackgroundService
{
    private bool Enabled => !string.Equals(configuration["Herberger:Workflows:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.RegisterPlatformWorkflows();
        return Enabled ? base.StartAsync(cancellationToken) : Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        stoppingToken.ThrowIfCancellationRequested();
        await host.StartAsync(stoppingToken).ConfigureAwait(false);

        try
        {
            LogStarted(logger);
            await ReconcileOnStartupAsync(stoppingToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            do
            {
                try
                {
                    await intake.SchedulePendingAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogIntakeFailed(logger, ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        finally
        {
            // Concurrent StopAsync callers wait on this execution task; Workflow Core must stop only once.
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task ReconcileOnStartupAsync(CancellationToken stoppingToken)
    {
        try
        {
            var (started, announced) = await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            LogReconciled(logger, started, announced);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Persisted workflows still resume; only the repair is skipped until the next start.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReconcileFailed(logger, ex);
        }
    }

    /// <summary>Starts missing workflows and announces unconsumed job ends. Returns how many of each.</summary>
    public async Task<(int Started, int Announced)> ReconcileAsync(CancellationToken cancellationToken)
    {
        var unstarted = await database.ReadAsync(s => ListUnstartedAnalysesQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var analysis in unstarted)
        {
            await analyses.StartAsync(analysis.Id, analysis.ExistingInstanceId, cancellationToken).ConfigureAwait(false);
        }

        var ended = await database.ReadAsync(s => ListUnconsumedJobEndsQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var jobId in ended)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), new AttemptEndedData(Guid.Empty, "reconciled"))
                .ConfigureAwait(false);
        }

        return (unstarted.Count, ended.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The workflow engine started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup reconciliation started {Started} missing workflows and announced {Announced} job ends")]
    private static partial void LogReconciled(ILogger logger, int started, int announced);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Startup reconciliation failed; persisted workflows still resume")]
    private static partial void LogReconcileFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduling pending intake failed; it will retry")]
    private static partial void LogIntakeFailed(ILogger logger, Exception exception);
}
