using Herberger.Platform.Persistence.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Jobs;

/// <summary>
/// Once the Platform is ready, and then every 30 seconds, ends claims without progress for 5 minutes (FR-030).
/// The first sweep runs at once, so claims that went stale while the Platform was stopped expire then. Uses <see cref="TimeProvider"/> so tests
/// control time; <c>Herberger:Jobs:ExpirySweepEnabled=false</c> turns the sweep off for tests that expire claims
/// themselves.
/// </summary>
public sealed partial class ClaimExpiryService(
    IServiceProvider services, PlatformReadiness readiness, TimeProvider time, IConfiguration configuration, ILogger<ClaimExpiryService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var expiryEnabled = configuration.GetValue("Herberger:Jobs:ExpirySweepEnabled", true);
        var revocationEnabled = configuration.GetValue("Herberger:Jobs:RevocationSweepEnabled", true);
        if (!expiryEnabled && !revocationEnabled)
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                var coordinator = services.GetRequiredService<JobCoordinator>();
                var moreRevocations = revocationEnabled;
                var moreExpirations = expiryEnabled;
                do
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    if (moreRevocations)
                    {
                        moreRevocations = await coordinator.SettleRevokedAttemptsAsync(stoppingToken).ConfigureAwait(false) == JobCoordinator.SettlementBatchSize;
                    }

                    if (moreExpirations)
                    {
                        var expired = await coordinator.ExpireStaleClaimsAsync(stoppingToken).ConfigureAwait(false);
                        if (expired > 0)
                        {
                            LogExpired(logger, expired);
                        }

                        moreExpirations = expired == JobCoordinator.SettlementBatchSize;
                    }
                }
                while (moreRevocations || moreExpirations);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sweeping job claims failed; retrying on the next tick.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
