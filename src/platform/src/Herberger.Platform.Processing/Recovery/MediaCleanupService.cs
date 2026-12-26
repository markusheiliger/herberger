using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Recovery;

public sealed partial class MediaCleanupService(
    PlatformDatabase database, PlatformReadiness readiness, ObjectStore objectStore, IConfiguration configuration,
    TimeProvider time, ILogger<MediaCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan _storageBudget = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Media:CleanupEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The database transaction rolls back, leaving the batch available for retry.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    public Task SweepAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(async session =>
        {
            await MediaCleanupQueue.DiscoverAsync(session, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            foreach (var key in await MediaCleanupQueue.TakeAsync(session, time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
            {
                if (!await MediaCleanupQueue.TryLockObjectAsync(session, key, cancellationToken).ConfigureAwait(false))
                {
                    await MediaCleanupQueue.DeferAsync(session, key, time.GetUtcNow().AddSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    await StorageDeadline.RunAsync(ct => objectStore.DeleteAsync(key, ct), _storageBudget, time, cancellationToken)
                        .ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Retain this object for retry without preventing cleanup of other objects.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogDeleteFailed(logger, StorageFailure.Describe(ex));
                    await MediaCleanupQueue.RetryAsync(session, key, time.GetUtcNow().AddSeconds(30), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await MediaCleanupQueue.CompleteAsync(session, key, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media object cleanup failed; the object will be retried: {Failure}")]
    private static partial void LogDeleteFailed(ILogger logger, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media cleanup batch failed and will be retried.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
