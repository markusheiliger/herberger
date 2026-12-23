using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Api.Uploads;

/// <summary>
/// Once the Platform is ready, and then every 15 minutes, aborts upload sessions inactive for 24 hours and removes
/// their parts (research R5). The first pass runs at once, so sessions abandoned while the Platform was stopped go
/// then.
/// </summary>
public sealed partial class AbandonedUploadCleanup(
    IServiceScopeFactory scopes, PlatformDatabase database, ObjectStore objectStore, PlatformReadiness readiness,
    TimeProvider time, ILogger<AbandonedUploadCleanup> logger)
    : BackgroundService
{
    public static readonly TimeSpan InactivityLimit = TimeSpan.FromHours(24);
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>Cleans interrupted creations and abandoned sessions; returns how many uploads were cleaned.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        var now = time.GetUtcNow();
        var inactiveSince = now - InactivityLimit;
        var total = 0;
        while (await CleanupInterruptedCreationAsync(now, cancellationToken).ConfigureAwait(false))
        {
            total++;
        }

        while (true)
        {
            var ids = await database.ReadAsync(
                s => new ListAbandonedUploadSessionsQuery(inactiveSince).ExecuteAsync(s, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var id in ids)
            {
                if (await uploads.AbortAbandonedAsync(id, inactiveSince, cancellationToken).ConfigureAwait(false))
                {
                    total++;
                }
            }

            if (ids.Count < 100)
            {
                return total;
            }
        }
    }

    private Task<bool> CleanupInterruptedCreationAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        database.WriteAsync(async session =>
        {
            var key = await new ClaimInterruptedUploadCreationCommand(now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            if (key is null)
            {
                return false;
            }

            await objectStore.AbortMultipartUploadsForKeyAsync(key, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleaned up {Count} abandoned uploads")]
    private static partial void LogAborted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cleaning up abandoned uploads failed; it runs again later")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
