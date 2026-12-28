using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Authorization;

/// <summary>Removes Access Denial entries older than 90 days after readiness and then daily (FR-005).</summary>
public sealed partial class AccessDenialPurgeService(
    PlatformDatabase database, PlatformReadiness readiness, TimeProvider time, ILogger<AccessDenialPurgeService> logger)
    : BackgroundService
{
    internal static DateTimeOffset RetentionCutoff(TimeProvider time) => time.GetUtcNow().AddDays(-90);

    private Task<int> PurgeAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(
            s => new PurgeAccessDenialsCommand(RetentionCutoff(time)).ExecuteAsync(s, cancellationToken),
            cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), time);
        do
        {
            try
            {
                await PurgeAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPurgeFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging old access denials failed")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
