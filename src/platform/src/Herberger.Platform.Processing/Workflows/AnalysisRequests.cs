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

        await TryStartAsync(id, cancellationToken).ConfigureAwait(false);
        return id;
    }

    public async Task SchedulePendingAsync(CancellationToken cancellationToken)
    {
        var pending = await database.ReadAsync(s => ListUnstartedAnalysesQuery.ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in pending)
        {
            await TryStartAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TryStartAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await database.WriteAsync(async s =>
            {
                var (pending, existing) = await ListUnstartedAnalysesQuery.LockAsync(s, id, AnalysisWorkflow.Name, cancellationToken)
                    .ConfigureAwait(false);
                if (pending)
                {
                    var instanceId = existing
                        ?? await host.StartWorkflow(AnalysisWorkflow.Name, 1, new AnalysisData { AnalysisId = id }, id.ToString("N"))
                            .ConfigureAwait(false);
                    await new RecordWorkflowInstanceCommand(id, instanceId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The request is committed; the reconciler retries pending starts.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogStartFailed(logger, ex, id);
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
#pragma warning disable CA1031 // The withdrawal is stored; a workflow that isn't woken only stays idle.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogWakeFailed(logger, ex, jobId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waking the workflow of withdrawn job {JobId} failed.")]
    private static partial void LogWakeFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduling analysis {AnalysisId} failed; it will retry")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, Guid analysisId);
}
