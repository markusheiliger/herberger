using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts media intake for a completed video upload.</summary>
public sealed class MediaIntake(IWorkflowHost host, PlatformDatabase database)
{
    public async Task SchedulePendingAsync(CancellationToken cancellationToken)
    {
        var pending = await database.ReadAsync(
            s => ListUnstartedIntakesQuery.ExecuteAsync(s, MediaIntakeWorkflow.Name, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        foreach (var videoId in pending)
        {
            await database.WriteAsync(async s =>
            {
                if (await LockUnstartedIntakeQuery.ExecuteAsync(s, videoId, MediaIntakeWorkflow.Name, cancellationToken)
                    .ConfigureAwait(false))
                {
                    await host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N"))
                        .ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
