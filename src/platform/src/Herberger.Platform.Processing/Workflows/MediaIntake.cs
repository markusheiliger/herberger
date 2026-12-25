using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Submits committed pending videos for inspection, even if the upload request never returned.</summary>
public sealed partial class MediaIntake(
    PlatformDatabase database, PlatformReadiness readiness, IWorkflowHost host, IConfiguration configuration,
    TimeProvider time, ILogger<MediaIntake> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Workflows:Enabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                await ScheduleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The pending video remains durable and can be retried on the next tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogBatchFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private Task ScheduleAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(async session =>
        {
            foreach (var videoId in await PendingVideoIntake.TakeAsync(session, time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
            {
                var reference = videoId.ToString("N");
                var instance = await PendingVideoIntake.FindWorkflowAsync(session, reference, cancellationToken).ConfigureAwait(false);
                if (instance is null)
                {
                    try
                    {
                        instance = await host.StartWorkflow(MediaIntakeWorkflow.Name, 1,
                            new MediaIntakeData { VideoId = videoId }, reference).ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // A failed submission must not prevent other videos from being inspected.
                    catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        LogIntakeFailed(logger, ex, videoId);
                        await PendingVideoIntake.DeferAsync(session, videoId, time.GetUtcNow().AddSeconds(5), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                await PendingVideoIntake.RecordAsync(session, videoId, instance, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not schedule intake for video {VideoId}; it will be retried.")]
    private static partial void LogIntakeFailed(ILogger logger, Exception exception, Guid videoId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not reconcile pending video intake; it will be retried.")]
    private static partial void LogBatchFailed(ILogger logger, Exception exception);
}
