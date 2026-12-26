using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Api.Uploads;

/// <summary>
/// Closes inactive sessions and retries removal of multipart uploads and any uncommitted objects after readiness.
/// </summary>
public sealed partial class AbandonedUploadCleanup(
    PlatformDatabase database, PlatformReadiness readiness, ObjectStore objectStore, TimeProvider time,
    IConfiguration configuration, ILogger<AbandonedUploadCleanup> logger)
    : BackgroundService
{
    public static readonly TimeSpan InactivityLimit = TimeSpan.FromHours(24);
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _storageBudget = TimeSpan.FromSeconds(5);

    /// <summary>Closes one batch of abandoned sessions and processes one batch of due cleanup work.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var aborted = await database.WriteAsync(async session =>
        {
            await UploadCleanupQueue.QueueUnusedArtifactsAsync(session, now, now.AddSeconds(30), cancellationToken).ConfigureAwait(false);
            var ids = await new ListAbandonedUploadSessionsQuery(now - InactivityLimit)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            foreach (var id in ids)
            {
                await new AbortUploadSessionCommand(id, now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            }

            return ids.Count;
        }, cancellationToken).ConfigureAwait(false);
        await database.WriteAsync(async session =>
        {
            foreach (var upload in await UploadCleanupQueue.TakeAsync(session, now, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await StorageDeadline.RunAsync(async ct =>
                    {
                        // Deleting the object does not remove any parts left by an unconfirmed abort.
                        await objectStore.AbortMultipartUploadAsync(upload.TargetKey, upload.S3UploadId, ct).ConfigureAwait(false);
                        await objectStore.DeleteAsync(upload.TargetKey, ct).ConfigureAwait(false);
                    }, _storageBudget, time, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ex is OperationCanceledException)
                    {
                        throw StorageFailure.Sanitize("Closed upload cleanup failed", ex, cancellationToken);
                    }

                    LogUploadDeferred(logger, upload.Id, StorageFailure.Describe(ex));
                    await UploadCleanupQueue.RescheduleAsync(session, upload.Id, time.GetUtcNow().AddSeconds(30), cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                await UploadCleanupQueue.RescheduleAsync(session, upload.Id, dueAt: null, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        await database.WriteAsync(async session =>
        {
            foreach (var key in await UploadCreationQueue.TakeAsync(session, now, cancellationToken).ConfigureAwait(false))
            {
                DateTimeOffset? retryAt = null;
                try
                {
                    if (!await StorageDeadline.RunAsync(ct => objectStore.AbortMultipartCreationsAsync(key, ct),
                            _storageBudget, time, cancellationToken).ConfigureAwait(false))
                    {
                        retryAt = time.GetUtcNow().AddSeconds(30);
                    }
                }
                catch (Exception ex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ex is OperationCanceledException)
                    {
                        throw StorageFailure.Sanitize("Upload creation cleanup failed", ex, cancellationToken);
                    }

                    retryAt = time.GetUtcNow().AddSeconds(30);
                    LogCreationDeferred(logger, StorageFailure.Describe(ex));
                }

                await UploadCreationQueue.RescheduleAsync(session, key, retryAt, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        return aborted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Uploads:CleanupEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                var aborted = await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                if (aborted > 0)
                {
                    LogAborted(logger, aborted);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Aborted {Count} abandoned upload sessions")]
    private static partial void LogAborted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up abandoned uploads failed; it runs again later")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup for closed upload {UploadId} failed and will be retried: {Failure}")]
    private static partial void LogUploadDeferred(ILogger logger, Guid uploadId, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleanup for an uncommitted upload creation failed and will be retried: {Failure}")]
    private static partial void LogCreationDeferred(ILogger logger, string failure);
}
