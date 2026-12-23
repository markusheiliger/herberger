using Herberger.Platform.Persistence.ObjectDeletions;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Removes the stored objects of deleted videos and artifacts (FR-026). The keys are queued in the transaction that
/// deletes the owner, so a store failure or a stop right after the commit loses nothing:
/// <see cref="Recovery.ObjectDeletionSweeper"/> retries queued deletions until every object is gone. Deleting a
/// missing object succeeds, so draining is idempotent.
/// </summary>
public sealed partial class ObjectDeletions(PlatformDatabase database, ObjectStore objectStore, TimeProvider time, ILogger<ObjectDeletions> logger)
{
    private const int BatchSize = 100;

    /// <summary>Queues keys inside the caller's transaction.</summary>
    public Task QueueAsync(DbSession session, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        keys.Count == 0
            ? Task.CompletedTask
            : new QueueObjectDeletionsCommand(keys, time.GetUtcNow()).ExecuteAsync(session, cancellationToken);

    /// <summary>Queues keys on their own, for objects created after their owner was deleted.</summary>
    public Task QueueAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        database.WriteAsync(s => QueueAsync(s, keys, cancellationToken), cancellationToken);

    /// <summary>Deletes every queued object. A key that can't be deleted stays queued; returns how many keys remain.</summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken)
    {
        var remaining = 0;
        string? after = null;
        while (true)
        {
            var current = after;
            var keys = await database.ReadAsync(s => new ListPendingObjectDeletionsQuery(current, BatchSize).ExecuteAsync(s, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            foreach (var key in keys)
            {
                try
                {
                    if (!await TryDeleteAsync(key, cancellationToken).ConfigureAwait(false))
                    {
                        remaining++;
                    }
                }

                private async Task<bool> TryDeleteAsync(string key, CancellationToken cancellationToken)
                {
                    if (key.StartsWith("media/", StringComparison.Ordinal) && key.EndsWith("/playback.mp4", StringComparison.Ordinal))
                    {
                        return await database.WriteAsync(async session =>
                        {
                            if (!await new TryLockPlaybackRenditionQuery(key).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                            {
                                return false;
                            }

                            await objectStore.AbortMultipartUploadsForKeyAsync(key, cancellationToken).ConfigureAwait(false);
                            await objectStore.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
                            await new CompleteObjectDeletionCommand(key).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                            return true;
                        }, cancellationToken).ConfigureAwait(false);
                    }

                    await objectStore.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
                    await database.WriteAsync(s => new CompleteObjectDeletionCommand(key).ExecuteAsync(s, cancellationToken), cancellationToken)
                        .ConfigureAwait(false);
                    return true;
                }
#pragma warning disable CA1031 // A failed deletion is retried by the next drain.
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    remaining++;
                    LogDeleteFailed(logger, ex);
                }
            }

            if (keys.Count < BatchSize)
            {
                return remaining;
            }

            after = keys[^1];
        }
    }

    /// <summary>Attempts to drain the queue; the sweeper retries what fails here.</summary>
    public async Task TryDrainAsync(CancellationToken cancellationToken)
    {
        try
        {
            await DrainAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The deletion is committed and queued, so a later drain can retry.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogDrainFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An object could not be deleted; it stays queued and is retried")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draining the object deletion queue failed; it is retried")]
    private static partial void LogDrainFailed(ILogger logger, Exception exception);
}
