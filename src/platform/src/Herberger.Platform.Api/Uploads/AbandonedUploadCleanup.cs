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

    /// <summary>Aborts every abandoned session now; returns how many were aborted.</summary>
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
            catch (Exception ex) when (ex is Amazon.Runtime.AmazonServiceException || DependencyFailureHandler.IsDependencyFailure(ex))
            {
                LogSessionFailed(logger, ex, id);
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
            catch (Exception ex) when (ex is Amazon.Runtime.AmazonServiceException || DependencyFailureHandler.IsDependencyFailure(ex))
            {
                LogSessionFailed(logger, ex, id);
            }
        }

        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Aborted {Count} abandoned upload sessions")]
    private static partial void LogAborted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up abandoned uploads failed; it runs again later")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing upload data for session {SessionId} failed; it will retry")]
    private static partial void LogSessionFailed(ILogger logger, Exception exception, Guid sessionId);
}
