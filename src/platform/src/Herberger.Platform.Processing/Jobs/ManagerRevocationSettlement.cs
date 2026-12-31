using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Processing.Jobs;

/// <summary>Settles revoked Managers' attempts after readiness, resuming pending or failed work on restart.</summary>
public sealed partial class ManagerRevocationSettlement(
    PlatformDatabase database, JobCoordinator coordinator, PlatformReadiness readiness, TimeProvider time, ILogger<ManagerRevocationSettlement> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                await SettlePendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (NpgsqlException error)
            {
                LogSweepFailed(logger, error);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SettlePendingAsync(CancellationToken cancellationToken)
    {
        var afterId = Guid.Empty;
        while (true)
        {
            var page = await database.ReadAsync(s => new ListUnsettledManagersQuery(afterId).ExecuteAsync(s, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (page.Count == 0)
            {
                return;
            }

            foreach (var id in page)
            {
                try
                {
                    while (await coordinator.SettleRevokedManagerAsync(id, cancellationToken).ConfigureAwait(false) == 100)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                catch (NpgsqlException error)
                {
                    LogManagerFailed(logger, error, id);
                    await database.WriteAsync(s => new SetManagerSettlementStatusCommand(id, "retrying").ExecuteAsync(s, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            afterId = page[^1];
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Manager revocation settlement sweep failed; retrying on the next tick.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settling revoked Staff Manager {ManagerId} failed; it will retry.")]
    private static partial void LogManagerFailed(ILogger logger, Exception exception, Guid managerId);
}
