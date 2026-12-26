using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Staff;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Jobs;

/// <summary>
/// Once the Platform is ready, and then every 30 seconds, ends claims without progress for 5 minutes (FR-030)
/// and settles claims from revoked Staff Managers.
/// The first sweep runs at once, and full batches are followed by another sweep without waiting for the timer.
/// Uses <see cref="TimeProvider"/> so tests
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
        var expireClaims = configuration.GetValue("Herberger:Jobs:ExpirySweepEnabled", true);
        var maintainJobs = configuration.GetValue("Herberger:Jobs:MaintenanceEnabled", true);
        if (!expireClaims && !maintainJobs)
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var coordinator = services.GetRequiredService<JobCoordinator>();
                var expired = expireClaims ? await coordinator.ExpireStaleClaimsAsync(stoppingToken).ConfigureAwait(false) : 0;
                if (expired > 0)
                {
                    LogExpired(logger, expired);
                }

                var revoked = 0;
                if (maintainJobs)
                {
                    revoked = await coordinator.SettleRevokedClaimsAsync(stoppingToken).ConfigureAwait(false);
                    await coordinator.AnnounceJobFailuresAsync(stoppingToken).ConfigureAwait(false);
                }

                if (expired == ExpireStaleClaimsCommand.BatchSize || revoked == ExpireStaleClaimsCommand.BatchSize)
                {
                    await Task.Yield();
                    continue;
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

            if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} job claims expired.")]
    private static partial void LogExpired(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job maintenance failed; retrying on the next tick.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
