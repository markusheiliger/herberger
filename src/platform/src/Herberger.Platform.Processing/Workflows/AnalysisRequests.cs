using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Analyses;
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

        await StartAsync(id, null, cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Starts the workflow of an analysis that has none recorded yet, or records <paramref name="existingInstanceId"/>
    /// when one was started before the Platform stopped. The startup reconciler repeats a start that didn't finish.
    /// </summary>
    public async Task StartAsync(Guid analysisId, string? existingInstanceId, CancellationToken cancellationToken)
    {
        var instanceId = existingInstanceId
            ?? await host.StartWorkflow(AnalysisWorkflow.Name, 1, new AnalysisData { AnalysisId = analysisId }, analysisId.ToString("N"))
                .ConfigureAwait(false);
        await database.WriteAsync(
            s => new RecordWorkflowInstanceCommand(analysisId, instanceId).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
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
}
