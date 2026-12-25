using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts analysis workflows.</summary>
public sealed class AnalysisRequests(PlatformDatabase database, IWorkflowHost host, TimeProvider time)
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
}
