using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Options;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>The persisted state of one media intake.</summary>
public sealed class MediaIntakeData
{
    public Guid VideoId { get; set; }

    /// <summary>True when the video is gone or already inspected, so nothing is left to do.</summary>
    public bool Skip { get; set; }

    public MediaProperties? Properties { get; set; }

    public string? RejectionReason { get; set; }
}

/// <summary>
/// Inspects an uploaded video, prepares its playback rendition, then accepts or rejects it (FR-024, FR-025,
/// research R7). Started when a video upload completes; each step is persisted, so intake resumes after a restart.
/// </summary>
public sealed class MediaIntakeWorkflow : IWorkflow<MediaIntakeData>
{
    public const string Name = "media-intake";

    public string Id => Name;

    public int Version => 1;

    public void Build(IWorkflowBuilder<MediaIntakeData> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .StartWith<InspectVideoStep>()
                .Input(step => step.Data, data => data)
                .OnError(WorkflowErrorHandling.Retry, TimeSpan.FromSeconds(30))
            .Then<FinishIntakeStep>()
                .Input(step => step.Data, data => data)
                .OnError(WorkflowErrorHandling.Retry, TimeSpan.FromSeconds(30));
    }

    public static string PlaybackKey(Guid videoId) => $"media/{videoId:N}/playback.mp4";
}

/// <summary>Reads the video's properties with ffprobe and decides whether it is acceptable.</summary>
public sealed class InspectVideoStep(PlatformDatabase database, ObjectStore objectStore, MediaInspector inspector, IOptions<MediaLimits> limits)
    : StepBodyAsync
{
    public MediaIntakeData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;
        var video = await database.ReadAsync(s => new GetVideoQuery(Data.VideoId, null).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (video is null || video.InspectionState != EnumText.ToText(InspectionState.Pending))
        {
            Data.Skip = true;
            return ExecutionResult.Next();
        }

        var url = await objectStore.GetPresignedReadUrlAsync(video.SourceKey, ObjectStore.ProcessingReadLifetime).ConfigureAwait(false);
        Data.Properties = await inspector.InspectAsync(url, cancellationToken).ConfigureAwait(false);
        Data.RejectionReason = Data.Properties is null
            ? MediaAcceptance.UnreadableReason
            : MediaAcceptance.Evaluate(Data.Properties, limits.Value);
        return ExecutionResult.Next();
    }
}

/// <summary>Prepares the playback rendition of an acceptable video and records the outcome.</summary>
public sealed class FinishIntakeStep(PlatformDatabase database, ObjectStore objectStore, MediaPreparer preparer) : StepBodyAsync
{
    public const string PreparationFailedReason =
        "The video could not be prepared for playback. Import it through the Client so it can be converted, then upload it again.";

    public MediaIntakeData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Data.Skip)
        {
            return ExecutionResult.Next();
        }

        var cancellationToken = context.CancellationToken;
        var reason = Data.RejectionReason;
        if (reason is null)
        {
            var video = await database.ReadAsync(s => new GetVideoQuery(Data.VideoId, null).ExecuteAsync(s, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (video is null)
            {
                return ExecutionResult.Next();
            }

            var url = await objectStore.GetPresignedReadUrlAsync(video.SourceKey, ObjectStore.ProcessingReadLifetime).ConfigureAwait(false);
            var playbackKey = MediaIntakeWorkflow.PlaybackKey(Data.VideoId);
            if (await preparer.PrepareAsync(
                url, file => PublishPlaybackAsync(file, playbackKey, cancellationToken), cancellationToken).ConfigureAwait(false))
            {
                return ExecutionResult.Next();
            }

            reason = PreparationFailedReason;
        }

        await database.WriteAsync(
            s => new RecordInspectionCommand(Data.VideoId, InspectionState.Rejected, reason, null, Data.Properties).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return ExecutionResult.Next();
    }

    private Task PublishPlaybackAsync(Stream file, string playbackKey, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async session =>
            {
                // The update locks the video against deletion until its playback object is stored.
                var accepted = await new RecordInspectionCommand(Data.VideoId, InspectionState.Accepted, null, playbackKey, Data.Properties)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (accepted)
                {
                    await objectStore.PutAsync(playbackKey, file, MediaPreparer.PlaybackContentType, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);
}
