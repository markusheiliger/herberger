using Amazon.Runtime;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.MediaDeletions;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Processing.Media;

/// <summary>Resumes durable media deletions after readiness and confirms every object is absent before completion.</summary>
public sealed partial class MediaCleanupService(
    PlatformDatabase database, ObjectStore store, PlatformReadiness readiness, TimeProvider time, ILogger<MediaCleanupService> logger)
    : BackgroundService
{
    private const int BatchSize = 25;
    private static readonly TimeSpan _scanInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(_scanInterval, time);
        do
        {
            try
            {
                var operations = await database.ReadAsync(
                    s => new ListMediaDeletionsQuery(time.GetUtcNow(), BatchSize).ExecuteAsync(s, stoppingToken),
                    stoppingToken).ConfigureAwait(false);
                foreach (var id in operations)
                {
                    await ProcessAsync(id, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (NpgsqlException exception) when (exception.IsTransient)
            {
                LogDatabaseFailure(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task ProcessAsync(Guid id, CancellationToken cancellationToken)
    {
        await database.WriteAsync(s => new DiscoverMediaDeletionObjectsCommand(id, BatchSize).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var keys = await database.ReadAsync(s => new ListMediaDeletionObjectsQuery(id, BatchSize).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        foreach (var key in keys)
        {
            try
            {
                await store.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
                if (await store.GetInfoAsync(key, cancellationToken).ConfigureAwait(false) is not null)
                {
                    throw new IOException("Private storage still reports an object after deletion.");
                }
            }
            catch (Exception exception) when (exception is AmazonServiceException or HttpRequestException or IOException or TimeoutException)
            {
                LogStorageFailure(logger, id, exception.GetType().Name);
                await database.WriteAsync(s => new RetryMediaDeletionCommand(id, time.GetUtcNow() + _retryDelay).ExecuteAsync(s, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            await database.WriteAsync(s => new ConfirmMediaDeletionObjectCommand(id, key, time.GetUtcNow()).ExecuteAsync(s, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        await database.WriteAsync(s => new CompleteMediaDeletionCommand(id, time.GetUtcNow()).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media deletion {DeletionId} will retry after a storage error ({ErrorType}).")]
    private static partial void LogStorageFailure(ILogger logger, Guid deletionId, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media deletion processing will retry after a database failure.")]
    private static partial void LogDatabaseFailure(ILogger logger, Exception exception);
}
