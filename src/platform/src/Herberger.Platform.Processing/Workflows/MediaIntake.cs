using System.Data.Common;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts media intake for a completed video upload.</summary>
public sealed partial class MediaIntake(IWorkflowHost host, PlatformDatabase database, ILogger<MediaIntake> logger)
{
    private const int RecoveryBatchSize = 100;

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
                var unstarted = await new ListUnstartedIntakesQuery(MediaIntakeWorkflow.Name, 1, VideoId: videoId).ExecuteAsync(session, cancellationToken)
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
        var started = 0;
        KeysetCursor? after = null;
        while (true)
        {
            var query = new ListUnstartedIntakesQuery(MediaIntakeWorkflow.Name, RecoveryBatchSize, after);
            var unstarted = await database.ReadAsync(s => query.ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
            foreach (var candidate in unstarted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await EnsureStartedAsync(candidate.Id, cancellationToken).ConfigureAwait(false))
                    {
                        started++;
                    }
                }
                // Workflow Core's PostgreSQL provider can wrap the underlying database error.
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                    && (ex is DbException or TimeoutException || ex.InnerException is DbException or TimeoutException))
                {
                    LogIntakeStartFailed(logger, ex, candidate.Id);
                }
            }

            if (unstarted.Count < RecoveryBatchSize)
            {
                return started;
            }

            var last = unstarted[^1];
            after = new KeysetCursor(last.CreatedAt, last.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting media intake for video {VideoId} failed; reconciliation will retry.")]
    private static partial void LogIntakeStartFailed(ILogger logger, Exception exception, Guid videoId);
}
