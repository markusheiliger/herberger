using System.Data.Common;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;
using WorkflowCore.Services;

namespace Herberger.Platform.Processing.Recovery;

/// <summary>
/// Once the Platform is ready, starts embedded Workflow Core, which resumes every persisted workflow, then keeps repairing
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
    IConfiguration configuration,
    ILogger<StartupReconciler> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private static readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(5);
    private Guid _afterAnalysis;
    private Guid _afterJob;

    private bool Enabled => !string.Equals(configuration["Herberger:Workflows:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.RegisterPlatformWorkflows();
        return Enabled ? base.StartAsync(cancellationToken) : Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        await StartHostAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            LogStarted(logger);
            await ReconcileUntilStoppedAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The lifecycle publisher can already be disposed during host teardown.
            }
        }
    }

    private async Task StartHostAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                await host.StartAsync(stoppingToken).ConfigureAwait(false);
                return;
            }
#pragma warning disable CA1031 // Undo any partial start before retrying transient failures or surfacing permanent ones.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
                if (ex is not (DbException { IsTransient: true } or TimeoutException))
                {
                    throw;
                }

                LogStartFailed(logger, ex);
            }

            await Task.Delay(_retryInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task ReconcileUntilStoppedAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_retryInterval);
        do
        {
            try
            {
                var (started, announced) = await ReconcileAsync(stoppingToken).ConfigureAwait(false);
                if (started > 0 || announced > 0)
                {
                    LogReconciled(logger, started, announced);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The next tick retries durable reconciliation work.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogReconcileFailed(logger, ex);
            }
        }
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Starts missing workflows and announces unconsumed job ends. Returns how many of each.</summary>
    internal async Task<(int Started, int Announced)> ReconcileAsync(CancellationToken cancellationToken)
    {
        var unstarted = await database.ReadAsync(s => ListUnstartedAnalysesQuery.ExecuteAsync(s, _afterAnalysis, BatchSize, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var started = 0;
        foreach (var analysisId in unstarted)
        {
            if (await analyses.TryStartAsync(analysisId, cancellationToken).ConfigureAwait(false))
            {
                started++;
            }
        }

        _afterAnalysis = unstarted.Count == BatchSize ? unstarted[^1] : Guid.Empty;
        var ended = await database.ReadAsync(s => ListUnconsumedJobEndsQuery.ExecuteAsync(s, _afterJob, BatchSize, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var announced = 0;
        foreach (var jobId in ended)
        {
            try
            {
                await host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), new AttemptEndedData(Guid.Empty, "reconciled"))
                    .ConfigureAwait(false);
                announced++;
            }
#pragma warning disable CA1031 // Retry the unconsumed event on the next pass without blocking the rest of this batch.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogPublishFailed(logger, ex, jobId);
            }
        }

        _afterJob = ended.Count == BatchSize ? ended[^1] : Guid.Empty;
        return (started, announced);
    }

    internal static IWorkflowHost CreateWorkflowHost(IServiceProvider services)
    {
        IEnumerable<IBackgroundTask> workers = services.GetServices<IBackgroundTask>().Select(worker => new StartTrackedWorker(worker)).ToArray();
        return ActivatorUtilities.CreateInstance<WorkflowHost>(services, workers);
    }

    // Workflow Core stops every registered worker, even those a failed start never reached.
    private sealed class StartTrackedWorker(IBackgroundTask worker) : IBackgroundTask
    {
        private bool _startAttempted;

        public void Start()
        {
            _startAttempted = true;
            worker.Start();
        }

        public void Stop()
        {
            if (_startAttempted)
            {
                worker.Stop();
                _startAttempted = false;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The workflow engine started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The workflow engine could not start; it will retry")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Workflow reconciliation started {Started} missing workflows and announced {Announced} job ends")]
    private static partial void LogReconciled(ILogger logger, int started, int announced);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Workflow reconciliation failed; it will retry")]
    private static partial void LogReconcileFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not republish the outcome for job {JobId}; it will be retried")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, Guid jobId);
}
