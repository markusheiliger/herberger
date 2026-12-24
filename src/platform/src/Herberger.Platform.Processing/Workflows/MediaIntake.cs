using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts media intake for a completed video upload.</summary>
public sealed partial class MediaIntake(IWorkflowHost host, PlatformDatabase database, ILogger<MediaIntake> logger)
{
    public async Task SchedulePendingAsync(CancellationToken cancellationToken)
    {
        var pending = await database.ReadAsync(
            s => ListUnstartedIntakesQuery.ExecuteAsync(s, MediaIntakeWorkflow.Name, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        foreach (var videoId in pending)
        {
            try
            {
                await database.WriteAsync(async s =>
                {
                    if (!await LockUnstartedIntakeQuery.ExecuteAsync(s, videoId, MediaIntakeWorkflow.Name, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        return;
                    }

                    try
                    {
                        await host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N"))
                            .ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // The start uses a separate workflow-store transaction; keep the retry order on failure.
                    catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                    {
                        LogStartFailed(logger, ex, videoId);
                        await LockUnstartedIntakeQuery.RotateAsync(s, videoId, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A failed transaction must not skip the other pending videos.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                LogStartFailed(logger, ex, videoId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduling intake for video {VideoId} failed; it will retry")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, Guid videoId);
}
