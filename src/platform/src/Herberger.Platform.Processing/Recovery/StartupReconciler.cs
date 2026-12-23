using System.Data.Common;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Recovery;

/// <summary>
/// Once the Platform is ready, starts embedded Workflow Core. At startup and then every 30 seconds, starts missing
/// analysis workflows and announces jobs that ended without their workflow hearing about it (FR-027, FR-031)
/// and schedules missing intake workflows (FR-024). Repeating a job-end announcement is harmless because it is
/// keyed to the job and the workflow re-reads the stored state. With
/// <c>Herberger:Workflows:Enabled=false</c> (hosts without a database, such as contract tests) workflows are
/// registered and can be queued, but nothing runs them.
/// </summary>
public sealed partial class StartupReconciler(
    IWorkflowHost host,
    PlatformReadiness readiness,
    PlatformDatabase database,
    AnalysisRequests analyses,
    MediaIntake intake,
    PlaybackScratch scratch,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<StartupReconciler> logger) : BackgroundService
{
    public static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(30);

    private const int JobEndBatchSize = 100;

    private bool Enabled => !string.Equals(configuration["Herberger:Workflows:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.RegisterPlatformWorkflows();
        return Enabled ? base.StartAsync(cancellationToken) : Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            await scratch.ReclaimAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException or TimeoutException)
        {
            LogScratchRecoveryFailed(logger, ex);
        }

        await host.StartAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            LogStarted(logger);
            await ReconcileAtStartupAsync(stoppingToken).ConfigureAwait(false);
            await RecoverPeriodicallyAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            // All shutdown callers await this execution; Workflow Core cannot be stopped twice.
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not reclaim abandoned playback scratch; it is retried during preparation, deletion, or the next startup")]
    private static partial void LogScratchRecoveryFailed(ILogger logger, Exception exception);

    private async Task ReconcileAtStartupAsync(CancellationToken stoppingToken)
    {
        try
        {
            var (started, announced, intakes) = await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            LogReconciled(logger, started, announced, intakes);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Persisted workflows still resume; recovery also runs periodically.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReconcileFailed(logger, ex);
        }
    }

    private async Task RecoverPeriodicallyAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RecoveryInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await analyses.RecoverAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is DbException or TimeoutException)
                {
                    LogAnalysisRecoveryFailed(logger, ex);
                }

                try
                {
                    await AnnounceJobEndsAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // A failed pass is retried on the next tick.
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    LogJobEndRecoveryFailed(logger, ex);
                }

                try
                {
                    var started = await intake.RecoverAsync(stoppingToken).ConfigureAwait(false);
                    if (started > 0)
                    {
                        LogIntakesRecovered(logger, started);
                    }
                }
#pragma warning disable CA1031 // A failed pass is retried on the next tick.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    LogIntakeRecoveryFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Starts missing workflows and media intakes and announces unconsumed job ends. Returns how many of each.</summary>
    public async Task<(int Started, int Announced, int Intakes)> ReconcileAsync(CancellationToken cancellationToken)
    {
        var started = await analyses.RecoverAsync(cancellationToken).ConfigureAwait(false);
        var announced = await AnnounceJobEndsAsync(cancellationToken).ConfigureAwait(false);
        var intakes = await intake.RecoverAsync(cancellationToken).ConfigureAwait(false);
        return (started, announced, intakes);
    }

    // Archive and delete only write terminal state. Read committed job ends in pages, including withdrawals that
    // never published an event. An intermediate retry leaves the workflow waiting on the same job.
    private async Task<int> AnnounceJobEndsAsync(CancellationToken cancellationToken)
    {
        var announced = 0;
        Guid? after = null;
        while (true)
        {
            var query = new ListUnconsumedJobEndsQuery(after, JobEndBatchSize);
            var ended = await database.ReadAsync(s => query.ExecuteAsync(s, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            foreach (var jobId in ended)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), new AttemptEndedData(Guid.Empty, "reconciled"))
                        .ConfigureAwait(false);
                    announced++;
                }
#pragma warning disable CA1031 // The terminal state remains persisted, so the next pass can retry this job.
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    LogJobEndAnnouncementFailed(logger, ex, jobId);
                }
            }

            if (ended.Count < JobEndBatchSize)
            {
                return announced;
            }

            after = ended[^1];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The workflow engine started")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup reconciliation started {Started} missing workflows and {Intakes} media intakes and announced {Announced} job ends")]
    private static partial void LogReconciled(ILogger logger, int started, int announced, int intakes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Started {Count} media intakes that were never scheduled")]
    private static partial void LogIntakesRecovered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recovering media intakes failed; retrying on the next tick")]
    private static partial void LogIntakeRecoveryFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for unrecorded analysis workflows failed; retrying on the next tick")]
    private static partial void LogAnalysisRecoveryFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for unconsumed job ends failed; retrying on the next tick")]
    private static partial void LogJobEndRecoveryFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Announcing the end of job {JobId} failed; retrying on the next tick")]
    private static partial void LogJobEndAnnouncementFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Startup reconciliation failed; persisted workflows still resume")]
    private static partial void LogReconcileFailed(ILogger logger, Exception exception);
}
