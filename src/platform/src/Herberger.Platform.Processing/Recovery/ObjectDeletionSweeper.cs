using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Processing.Media;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Herberger.Platform.Processing.Recovery;

/// <summary>
/// Once the Platform is ready, and then every 30 seconds, removes the objects of deleted videos and artifacts that
/// a failed or interrupted deletion left queued (FR-026). The first pass runs at once, so deletions interrupted
/// by a stop finish at the next start. <c>Herberger:ObjectDeletions:SweepEnabled=false</c> turns the sweep off for
/// tests that drain the queue themselves.
/// </summary>
public sealed class ObjectDeletionSweeper(
    IServiceProvider services, PlatformReadiness readiness, TimeProvider time, IConfiguration configuration) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:ObjectDeletions:SweepEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            // Failures are logged by the drain and retried on the next tick.
            await services.GetRequiredService<ObjectDeletions>().TryDrainAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
