using Amazon.Runtime;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.MediaDeletions;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Processing.Media;

/// <summary>Resumes durable media cleanup once initialization has succeeded (FR-026).</summary>
public sealed partial class MediaCleanupService(
    PlatformDatabase database, PlatformReadiness readiness, ObjectStore objectStore, TimeProvider time, ILogger<MediaCleanupService> logger)
    : BackgroundService
{
    private const int PageSize = 32;
    private const int ObjectBatch = 64;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), time);
        do
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                LogRepositoryFailure(logger, ex is PostgresException pg ? pg.SqlState : ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        OpenMediaDeletion? after = null;
        while (true)
        {
            var operations = await database.ReadAsync(
                s => new ListOpenMediaDeletionsQuery(after, PageSize).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
            foreach (var operation in operations)
            {
                await CleanAsync(operation, cancellationToken).ConfigureAwait(false);
                after = operation;
            }

            if (operations.Count < PageSize)
            {
                return;
            }
        }
    }

    private async Task CleanAsync(OpenMediaDeletion operation, CancellationToken cancellationToken)
    {
        var id = operation.Id;
        if (operation.Discovering)
        {
            await database.WriteAsync(
                s => new DiscoverMediaDeletionObjectsCommand(id, ObjectBatch).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        var keys = await database.ReadAsync(
            s => new ListPendingMediaDeletionObjectsQuery(id, ObjectBatch).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        foreach (var key in keys)
        {
            var confirmed = await RemoveAsync(id, key, cancellationToken).ConfigureAwait(false);
            await database.WriteAsync(
                s => new RecordMediaRemovalCommand(id, key, time.GetUtcNow(), confirmed).ExecuteAsync(s, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (!confirmed)
            {
                return;
            }
        }

        await database.WriteAsync(
            s => new FinishMediaDeletionCommand(id, time.GetUtcNow()).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> RemoveAsync(Guid id, string key, CancellationToken cancellationToken)
    {
        try
        {
            await objectStore.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            if (await objectStore.GetInfoAsync(key, cancellationToken).ConfigureAwait(false) is null)
            {
                return true;
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is AmazonServiceException or HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            // The operation ID is safe to log; storage exceptions can contain private keys.
        }

        LogRemovalRetry(logger, id);
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Storage cleanup for {DeletionId} could not confirm object removal and will retry.")]
    private static partial void LogRemovalRetry(ILogger logger, Guid deletionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media cleanup worker could not access its database ({Failure}) and will retry.")]
    private static partial void LogRepositoryFailure(ILogger logger, string failure);
}
