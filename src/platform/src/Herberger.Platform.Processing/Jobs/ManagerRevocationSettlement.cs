using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Processing.Jobs;

public sealed partial class ManagerRevocationSettlement(
    PlatformDatabase database, PlatformReadiness readiness, JobCoordinator coordinator, TimeProvider time,
    ILogger<ManagerRevocationSettlement> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                var ids = await database.ReadAsync(s => ListUnsettledManagersQuery.ExecuteAsync(s, stoppingToken), stoppingToken).ConfigureAwait(false);
                foreach (var id in ids)
                {
                    try
                    {
                        await coordinator.SettleRevokedManagerAsync(id, stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsDependencyFailure(ex))
                    {
                        LogManagerFailed(logger, id, ex);
                        await database.WriteAsync(
                            s => new SaveManagerSettlementCommand(id, Failed: true).ExecuteAsync(s, stoppingToken), stoppingToken)
                            .ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (IsDependencyFailure(ex))
            {
                LogSweepFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private static bool IsDependencyFailure(Exception ex) => ex is NpgsqlException or TimeoutException or IOException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settlement for revoked Manager {ManagerId} failed; retrying on the next tick.")]
    private static partial void LogManagerFailed(ILogger logger, Guid managerId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read or update Manager revocation progress; retrying on the next tick.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
