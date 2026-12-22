using Herberger.Platform.Api.Readiness;
using Herberger.Platform.Persistence.Hosting;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Checks readiness every 2 seconds until the Platform is ready, then raises <see cref="PlatformReadiness"/> so
/// workflows, claim expiry, email dispatch and upload cleanup start (research R8, FR-035). Until then nothing
/// processes in the background, so a stamp whose initialization failed changes nothing.
/// </summary>
public sealed partial class ReadinessWatcher(ReadinessGate gate, PlatformReadiness readiness, ILogger<ReadinessWatcher> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if ((await gate.CheckAsync(stoppingToken).ConfigureAwait(false)).IsReady)
            {
                readiness.MarkReady();
                LogReady(logger);
                return;
            }

            await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The Platform is ready; background processing starts")]
    private static partial void LogReady(ILogger logger);
}
