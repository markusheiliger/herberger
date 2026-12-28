using System.Globalization;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Herberger.Platform.Email.Outbox;

public sealed partial class JobFailureRecipientsEnqueuer(
    PlatformDatabase database, PlatformReadiness readiness, EmailOutbox outbox, TimeProvider time,
    IConfiguration configuration, ILogger<JobFailureRecipientsEnqueuer> logger) : BackgroundService
{
    private const int PageSize = 100;

    public Task<int> EnqueuePageAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, PageSize);
        return database.WriteAsync(async session =>
        {
            var page = await new EnqueueCapturedRecipientsPageCommand(limit, time.GetUtcNow()).ExecuteAsync(session, cancellationToken)
                .ConfigureAwait(false);
            foreach (var recipient in page)
            {
                await outbox.EnqueueAsync(session, EmailTemplate.JobFailed, recipient.Email, new Dictionary<string, string?>
                {
                    ["jobId"] = recipient.JobId.ToString(),
                    ["jobKind"] = recipient.JobKind,
                    ["analysisId"] = recipient.AnalysisId.ToString(),
                    ["attemptCount"] = recipient.AttemptCount.ToString(CultureInfo.InvariantCulture),
                    ["failureReason"] = recipient.FailureReason,
                }, cancellationToken).ConfigureAwait(false);
            }

            return page.Count;
        }, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Herberger:Email:JobFailureRecipientsEnabled", true))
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
                }
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                LogPageFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Queueing captured job failure recipients failed; retrying on the next tick.")]
    private static partial void LogPageFailed(ILogger logger, Exception exception);
}
