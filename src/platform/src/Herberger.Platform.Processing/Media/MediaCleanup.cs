using Amazon.Runtime;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Media;

/// <summary>Retries removal of objects whose metadata has already been deleted.</summary>
public sealed partial class MediaCleanup(
    ObjectStore store, PlatformDatabase database, PlatformReadiness readiness, ILogger<MediaCleanup> logger) : BackgroundService
{
    public async Task RemoveAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            var succeeded = true;
            try
            {
                await store.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            }

            public Task<bool?> IsCompleteAsync(Guid id, CancellationToken cancellationToken) =>
                database.ReadAsync(s => PendingMediaCleanup.IsDeletionCompleteAsync(s, id, cancellationToken), cancellationToken);
            catch (Exception ex) when (ex is AmazonServiceException or HttpRequestException or IOException or TimeoutException)
            {
                succeeded = false;
                LogDeleteFailed(logger, ex, key);
            }

            await database.WriteAsync(s => PendingMediaCleanup.RecordAttemptAsync(s, key, succeeded, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                await RemoveAsync(await database.ReadAsync(s => PendingMediaCleanup.ListAsync(s, stoppingToken), stoppingToken)
                    .ConfigureAwait(false), stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogCleanupFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting media object {ObjectKey} failed; it will retry")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception, string objectKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up deleted media failed; it will retry")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception);
}
