using System.Data.Common;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>
/// Starts analysis workflows and wakes them after withdrawals. Withdrawals run inside the caller's transaction (an
/// archive or a deletion), so the withdrawn jobs' workflows are woken only after that transaction commits.
/// </summary>
public sealed partial class AnalysisRequests(PlatformDatabase database, IWorkflowHost host, TimeProvider time, ILogger<AnalysisRequests> logger)
{
    private const int RecoveryBatchSize = 100;

    /// <summary>Stores a waiting analysis of an accepted video. Returns null when the video can't be analysed.</summary>
    public async Task<Guid?> RequestAsync(Guid videoId, Guid requestedBy, CancellationToken cancellationToken)
    {
        var id = Ids.New(time);
        var created = await database.WriteAsync(
            s => new CreateAnalysisCommand(id, videoId, requestedBy, time.GetUtcNow()).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (!created)
        {
            return null;
        }

        await TryEnsureStartedAsync(id, cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Retries unrecorded workflow starts and returns how many were successfully recorded.</summary>
    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        var recovered = 0;
        Guid? after = null;
        while (true)
        {
            var query = new ListUnstartedAnalysesQuery(AnalysisWorkflow.Name, RecoveryBatchSize, after);
            var unstarted = await database.ReadAsync(s => query.ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
            foreach (var analysis in unstarted)
            {
                if (await TryEnsureStartedAsync(analysis.Id, cancellationToken).ConfigureAwait(false))
                {
                    recovered++;
                }
            }

            if (unstarted.Count < RecoveryBatchSize)
            {
                return recovered;
            }

            after = unstarted[^1].Id;
        }
    }

    private async Task<bool> TryEnsureStartedAsync(Guid analysisId, CancellationToken cancellationToken)
    {
        try
        {
            return await database.WriteAsync(
                async s =>
                {
                    if (!await new LockUnrecordedAnalysisQuery(analysisId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }

                    // Re-read after locking: Workflow Core persists separately, so a failed record may already have an instance.
                    var candidates = await new ListUnstartedAnalysesQuery(AnalysisWorkflow.Name, 1, AnalysisId: analysisId)
                        .ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    if (candidates.Count == 0)
                    {
                        return false;
                    }

                    var instanceId = candidates[0].ExistingInstanceId
                        ?? await host.StartWorkflow(AnalysisWorkflow.Name, 1, new AnalysisData { AnalysisId = analysisId }, analysisId.ToString("N"))
                            .ConfigureAwait(false);
                    await new RecordWorkflowInstanceCommand(analysisId, instanceId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
        // Workflow Core's PostgreSQL provider can wrap the underlying database error.
        catch (Exception ex) when (ex is DbException or TimeoutException || ex.InnerException is DbException or TimeoutException)
        {
            LogStartFailed(logger, ex, analysisId);
            return false;
        }
    }

    /// <summary>Withdraws analyses within the caller's transaction; pass the result to <see cref="WakeAsync"/> after commit.</summary>
    public static Task<IReadOnlyList<Guid>> WithdrawAsync(DbSession session, WithdrawAnalysisCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.ExecuteAsync(session, cancellationToken);
    }

    /// <summary>Wakes the workflows of withdrawn jobs so they finish.</summary>
    public async Task WakeAsync(IReadOnlyList<Guid> withdrawnJobs)
    {
        ArgumentNullException.ThrowIfNull(withdrawnJobs);
        foreach (var jobId in withdrawnJobs)
        {
            try
            {
                await host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), new AttemptEndedData(Guid.Empty, "withdrawn"))
                    .ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The withdrawal is stored; reconciliation retries the wake while the Platform runs.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogWakeFailed(logger, ex, jobId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waking the workflow of withdrawn job {JobId} failed.")]
    private static partial void LogWakeFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting or recording the workflow for analysis {AnalysisId} failed; reconciliation will retry.")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, Guid analysisId);
}
