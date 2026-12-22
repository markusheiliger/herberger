using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Authorization;

/// <summary>Removes Access Denial entries older than 90 days, once a day (FR-005).</summary>
public sealed partial class AccessDenialPurgeService(PlatformDatabase database, TimeProvider time, ILogger<AccessDenialPurgeService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    public Task<int> PurgeAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(
            s => new PurgeAccessDenialsCommand(time.GetUtcNow() - Retention).ExecuteAsync(s, cancellationToken),
            cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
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
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging old access denials failed")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
