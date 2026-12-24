using Herberger.Platform.Persistence.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Jobs;

/// <summary>
/// Once the Platform is ready, and then every 30 seconds, ends claims without progress for 5 minutes (FR-030).
/// The first sweep runs at once against persisted claims, including those that expired while the Platform was
/// stopped. <c>Herberger:Jobs:ExpirySweepEnabled=false</c> turns the sweep off for tests that expire claims themselves.
/// </summary>
public sealed partial class ClaimExpiryService(
    JobCoordinator jobs, PlatformReadiness readiness, TimeProvider time, IConfiguration configuration, ILogger<ClaimExpiryService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Jobs:ExpirySweepEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                var expired = await jobs.ExpireStaleClaimsAsync(stoppingToken).ConfigureAwait(false);
                if (expired > 0)
                {
                    LogExpired(logger, expired);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed sweep is retried on the next tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} job claims expired.")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Expiring job claims failed; retrying on the next tick.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
