using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts media intake for a completed video upload.</summary>
public sealed class MediaIntake(IWorkflowHost host, PlatformDatabase database)
{
    /// <summary>
    /// Starts the intake of a pending video unless one was already started. Safe to repeat and to run concurrently:
    /// the upload's completion, its retries and startup recovery all call it and together start at most one intake.
    /// Returns true when this call started it.
    /// </summary>
    public Task<bool> EnsureStartedAsync(Guid videoId, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async session =>
            {
                await new LockMediaIntakeCommand(videoId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                var unstarted = await new ListUnstartedIntakesQuery(MediaIntakeWorkflow.Name, videoId).ExecuteAsync(session, cancellationToken)
                    .ConfigureAwait(false);
                if (unstarted.Count == 0)
                {
                    return false;
                }

                await host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N")).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>Starts the intake of every pending video that has none. Returns how many it started.</summary>
    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        var unstarted = await database.ReadAsync(
            s => new ListUnstartedIntakesQuery(MediaIntakeWorkflow.Name).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        var started = 0;
        foreach (var videoId in unstarted)
        {
            if (await EnsureStartedAsync(videoId, cancellationToken).ConfigureAwait(false))
            {
                started++;
            }
        }

        return started;
    }
}
