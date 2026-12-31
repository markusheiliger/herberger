using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Email.Outbox;

/// <summary>Drains durable recipient snapshots in bounded transactions, including after a restart.</summary>
public sealed partial class JobFailureRecipientsEnqueuer(
    PlatformDatabase database, PlatformReadiness readiness, TimeProvider time, IConfiguration configuration, ILogger<JobFailureRecipientsEnqueuer> logger)
    : BackgroundService
{
    private const int PageSize = 100;

    /// <summary>Queues at most <paramref name="limit"/> captured recipients and returns the number queued.</summary>
    public Task<int> EnqueuePageAsync(int limit, CancellationToken cancellationToken) =>
        database.WriteAsync(s => new EnqueueCapturedRecipientsPageCommand(limit, time.GetUtcNow()).ExecuteAsync(s, cancellationToken), cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Jobs:FailureRecipientsSweepEnabled", true))
        {
            return;
        }

        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                while (await EnqueuePageAsync(PageSize, stoppingToken).ConfigureAwait(false) == PageSize)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                }
            }
            catch (NpgsqlException error)
            {
                LogEnqueueFailed(logger, error);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Queuing captured job failure recipients failed; retrying on the next tick.")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception);
}
