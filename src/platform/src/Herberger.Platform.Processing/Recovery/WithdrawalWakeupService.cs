using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Recovery;

public sealed partial class WithdrawalWakeupService(
    PlatformDatabase database, PlatformReadiness readiness, IWorkflowHost host, IConfiguration configuration,
    TimeProvider time, ILogger<WithdrawalWakeupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Workflows:Enabled", true) ||
            !configuration.GetValue("Herberger:Workflows:WithdrawalWakeupsEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        // Polling for new work does not depend on the domain clock used for retry deadlines.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DispatchBatchAsync(stoppingToken).ConfigureAwait(false) == WithdrawalWakeups.BatchSize)
                {
                    await Task.Yield();
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Keep processing the durable queue after transient failures.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogBatchFailed(logger, ex);
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private Task<int> DispatchBatchAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(async session =>
        {
            var jobs = await WithdrawalWakeups.TakeAsync(session, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            foreach (var job in jobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // Publishing is at-least-once: a restarted dispatcher may repeat an event.
                    await host.PublishEvent(JobCoordinator.AttemptEndedEvent, job.ToString("N"),
                        new AttemptEndedData(Guid.Empty, "withdrawn")).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Workflow Core can fail before persisting the event; leave it queued.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogWakeFailed(logger, ex, job);
                    await WithdrawalWakeups.DeferAsync(session, job, time.GetUtcNow().AddSeconds(30), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await WithdrawalWakeups.CompleteAsync(session, job, cancellationToken).ConfigureAwait(false);
            }

            return jobs.Count;
        }, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waking the workflow of withdrawn job {JobId} failed; it will be retried.")]
    private static partial void LogWakeFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dispatching withdrawn job wakeups failed; the batch will be retried.")]
    private static partial void LogBatchFailed(ILogger logger, Exception exception);
}
