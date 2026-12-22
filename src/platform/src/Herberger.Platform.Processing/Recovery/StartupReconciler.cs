using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Recovery;

/// <summary>
/// Once the Platform is ready, starts embedded Workflow Core, which resumes every persisted workflow, then repairs
/// what a stop could have interrupted: analyses whose workflow was never recorded get one, and jobs that ended
/// without their workflow hearing about it are announced again (FR-027, FR-031, User Story 6). Repeating an
/// announcement is harmless because workflows re-read the job's stored state. Pending videos whose intake was
/// never scheduled get one, at startup and then every 30 seconds while the Platform runs (FR-024). With
/// <c>Herberger:Workflows:Enabled=false</c> (hosts without a database, such as contract tests) workflows are
/// registered and can be queued, but nothing runs them.
/// </summary>
public sealed partial class StartupReconciler(
    IWorkflowHost host,
    PlatformReadiness readiness,
    PlatformDatabase database,
    AnalysisRequests analyses,
    MediaIntake intake,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<StartupReconciler> logger) : BackgroundService
{
    private bool _started;

    public static readonly TimeSpan IntakeRecoveryInterval = TimeSpan.FromSeconds(30);

    private bool Enabled => !string.Equals(configuration["Herberger:Workflows:Enabled"], "false", StringComparison.OrdinalIgnoreCase);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        host.RegisterPlatformWorkflows();
        return Enabled ? base.StartAsync(cancellationToken) : Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        await host.StartAsync(stoppingToken).ConfigureAwait(false);
        _started = true;
        LogStarted(logger);

        try
        {
            var (started, announced, intakes) = await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            LogReconciled(logger, started, announced, intakes);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Persisted workflows still resume; only the repair is skipped until the next start.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReconcileFailed(logger, ex);
        }

        await RecoverIntakesPeriodicallyAsync(stoppingToken).ConfigureAwait(false);
    }

    private async Task RecoverIntakesPeriodicallyAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(IntakeRecoveryInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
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
        var unstarted = await database.ReadAsync(s => ListUnstartedAnalysesQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var analysis in unstarted)
        {
            await analyses.StartAsync(analysis.Id, analysis.ExistingInstanceId, cancellationToken).ConfigureAwait(false);
        }

        var ended = await database.ReadAsync(s => ListUnconsumedJobEndsQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var jobId in ended)
        {
            await host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), new AttemptEndedData(Guid.Empty, "reconciled"))
                .ConfigureAwait(false);
        }

        var intakes = await intake.RecoverAsync(cancellationToken).ConfigureAwait(false);
        return (unstarted.Count, ended.Count, intakes);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        if (!_started)
        {
            return;
        }

        try
        {
            await host.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Workflow Core's lifecycle publisher is also a transient background task and may already be disposed
            // at shutdown; the workers have stopped by then and persisted state is unaffected.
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Startup reconciliation failed; persisted workflows still resume")]
    private static partial void LogReconcileFailed(ILogger logger, Exception exception);
}
