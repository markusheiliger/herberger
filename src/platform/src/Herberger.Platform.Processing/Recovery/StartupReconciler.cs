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
    AttemptEndPublisher publisher,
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
            var startupReconciled = false;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            do
            {
                if (!startupReconciled)
                {
                    startupReconciled = await ReconcileOnStartupAsync(stoppingToken).ConfigureAwait(false);
                }

                try
                {
                    await AnnounceJobEndsAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogReconcileFailed(logger, ex);
                }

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
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            // Concurrent StopAsync callers wait on this execution task; Workflow Core must stop only once.
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<bool> ReconcileOnStartupAsync(CancellationToken stoppingToken)
    {
        try
        {
            var unstarted = await database.ReadAsync(s => ListUnstartedAnalysesQuery.ExecuteAsync(s, stoppingToken), stoppingToken)
                .ConfigureAwait(false);
            foreach (var analysis in unstarted)
            {
                await analyses.StartAsync(analysis.Id, analysis.ExistingInstanceId, stoppingToken).ConfigureAwait(false);
            }

            LogReconciled(logger, unstarted.Count);
            return true;
        }
#pragma warning disable CA1031 // Persisted workflows still resume; retry the repair on the next pass.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogReconcileFailed(logger, ex);
            return false;
        }
    }

    private async Task AnnounceJobEndsAsync(CancellationToken cancellationToken)
    {
        var ended = await database.ReadAsync(s => ListUnconsumedJobEndsQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var jobId in ended)
        {
            await publisher.TryPublishAsync(jobId, new AttemptEndedData(Guid.Empty, "reconciled"), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The workflow engine started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup reconciliation started {Started} missing workflows")]
    private static partial void LogReconciled(ILogger logger, int started);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Workflow reconciliation failed; it will retry")]
    private static partial void LogReconcileFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduling pending intake failed; it will retry")]
    private static partial void LogIntakeFailed(ILogger logger, Exception exception);
}
