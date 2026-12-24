using System.Data.Common;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Api.Uploads;

/// <summary>
/// Once the Platform is ready, and then every 15 minutes, aborts upload sessions inactive for 24 hours and removes
/// their parts and any uncommitted objects (research R5). The first pass runs at once, so sessions abandoned while the Platform was stopped go
/// then.
/// </summary>
public sealed partial class AbandonedUploadCleanup(
    IServiceScopeFactory scopes, PlatformDatabase database, ObjectStore store, PlatformReadiness readiness, TimeProvider time, ILogger<AbandonedUploadCleanup> logger)
    : BackgroundService
{
    public static readonly TimeSpan InactivityLimit = TimeSpan.FromHours(24);
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>Processes one batch of each cleanup kind; returns how many abandoned sessions were cleaned up.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        var inactiveSince = time.GetUtcNow() - InactivityLimit;
        var total = 0;
        var ids = await database.ReadAsync(
            s => new ListAbandonedUploadSessionsQuery(inactiveSince).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
        {
            try
            {
                if (await uploads.AbortAsync(id, inactiveSince, cancellationToken).ConfigureAwait(false))
                {
                    total++;
                }
            }
            catch (Exception ex) when (IsCleanupFailure(ex))
            {
                LogItemFailed(logger, ex, id);
                await database.WriteAsync(s => new RecordUploadCleanupFailureCommand(id).ExecuteAsync(s, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var creations = await database.ReadAsync(s => UploadCreation.ListExpiredAsync(s, inactiveSince, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in creations)
        {
            try
            {
                await database.WriteAsync(async s =>
                {
                    if (await UploadCreation.LockAsync(s, id, cancellationToken).ConfigureAwait(false) is { } key)
                    {
                        await store.AbortUntrackedMultipartUploadsAsync(key, cancellationToken).ConfigureAwait(false);
                        await UploadCreation.DeleteAsync(s, id, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsCleanupFailure(ex))
            {
                LogItemFailed(logger, ex, id);
                await database.WriteAsync(s => UploadCreation.RecordCleanupFailureAsync(s, id, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return total;
    }

    private static bool IsCleanupFailure(Exception ex) =>
        ex is Amazon.Runtime.AmazonServiceException or DbException || DependencyFailureHandler.IsDependencyFailure(ex);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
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
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Aborted {Count} abandoned upload sessions")]
    private static partial void LogAborted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up abandoned uploads failed; it runs again later")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing upload data for {UploadId} failed; it will retry")]
    private static partial void LogItemFailed(ILogger logger, Exception exception, Guid uploadId);
}
