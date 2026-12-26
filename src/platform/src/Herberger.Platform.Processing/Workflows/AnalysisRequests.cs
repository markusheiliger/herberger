using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts analysis workflows.</summary>
public sealed partial class AnalysisRequests(PlatformDatabase database, IWorkflowHost host, TimeProvider time, ILogger<AnalysisRequests> logger)
{
    /// <summary>Stores a waiting analysis of an accepted video, or returns the inspection state when it cannot be analysed.</summary>
    public async Task<(Guid? AnalysisId, string? InspectionState)> RequestAsync(Guid videoId, Guid requestedBy, string securityStamp, CancellationToken cancellationToken)
    {
        var id = Ids.New(time);
        var (created, inspectionState) = await database.WriteAsync(
            s => new CreateAnalysisCommand(id, videoId, requestedBy, securityStamp, time.GetUtcNow()).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (!created)
        {
            return (null, inspectionState);
        }

        await TryStartAsync(id, cancellationToken).ConfigureAwait(false);
        return (id, inspectionState);
    }

    /// <summary>
    /// Starts or finds the workflow for a committed analysis. A failed submission remains pending for reconciliation.
    /// </summary>
    public async Task<bool> TryStartAsync(Guid analysisId, CancellationToken cancellationToken)
    {
        try
        {
            return await database.WriteAsync(async session =>
            {
                if (!await AnalysisWorkflowSubmission.LockPendingAsync(session, analysisId, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                var reference = analysisId.ToString("N");
                var instanceId = await AnalysisWorkflowSubmission.FindInstanceAsync(session, reference, cancellationToken).ConfigureAwait(false)
                    ?? await host.StartWorkflow(AnalysisWorkflow.Name, 1, new AnalysisData { AnalysisId = analysisId }, reference).ConfigureAwait(false);
                await new RecordWorkflowInstanceCommand(analysisId, instanceId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The request already committed; only workflow submission will be retried.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogSubmissionFailed(logger, ex, analysisId);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not schedule analysis {AnalysisId}; it will be retried.")]
    private static partial void LogSubmissionFailed(ILogger logger, Exception exception, Guid analysisId);
}
