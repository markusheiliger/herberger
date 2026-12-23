using System.Globalization;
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
    public const string ProcessingTimedOutReason =
        "The video took too long to process. Import it through the Client to convert it, or upload a shorter clip.";
    private const int MaxTimeoutsPerStep = 3;
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(30);

    public string Id => Name;

    public int Version => 1;

    public void Build(IWorkflowBuilder<MediaIntakeData> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        // Source read failures leave the video pending and retry the current step with a fresh URL.
        builder
            .StartWith<InspectVideoStep>()
                .Input(step => step.Data, data => data)
                .OnError(WorkflowErrorHandling.Retry, _retryDelay)
            .Then<FinishIntakeStep>()
                .Input(step => step.Data, data => data)
                .OnError(WorkflowErrorHandling.Retry, _retryDelay);
    }

    public static string PlaybackKey(Guid videoId) => $"media/{videoId:N}/playback.mp4";

    // Workflow Core persists this count on the step's execution pointer. Its error retry
    // count also includes object-store failures, which must not spend the media timeout budget.
    internal static ExecutionResult? RetryAfterTimeout(IStepExecutionContext context)
    {
        var timeouts = Convert.ToInt32(context.PersistenceData, CultureInfo.InvariantCulture) + 1;
        return timeouts < MaxTimeoutsPerStep ? ExecutionResult.Sleep(_retryDelay, timeouts) : null;
    }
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
        try
        {
            Data.Properties = await inspector.InspectAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (MediaProcessTimeoutException)
        {
            if (MediaIntakeWorkflow.RetryAfterTimeout(context) is { } retry)
            {
                return retry;
            }

            Data.RejectionReason = MediaIntakeWorkflow.ProcessingTimedOutReason;
            return ExecutionResult.Next();
        }

        Data.RejectionReason = Data.Properties is null
            ? MediaAcceptance.UnreadableReason
            : MediaAcceptance.Evaluate(Data.Properties, limits.Value);
        return ExecutionResult.Next();
    }
}

/// <summary>Prepares the playback rendition of an acceptable video and records the outcome.</summary>
public sealed class FinishIntakeStep(PlatformDatabase database, ObjectStore objectStore, MediaPreparer preparer, ObjectDeletions objectDeletions) : StepBodyAsync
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
        var (result, drain) = await database.WriteAsync(session => FinishAsync(session, context), cancellationToken).ConfigureAwait(false);
        if (drain)
        {
            await objectDeletions.TryDrainAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<(ExecutionResult Result, bool Drain)> FinishAsync(DbSession session, IStepExecutionContext context)
    {
        var cancellationToken = context.CancellationToken;
        var renditionKey = MediaIntakeWorkflow.PlaybackKey(Data.VideoId);
        if (!await new TryLockPlaybackRenditionQuery(renditionKey).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
        {
            return (ExecutionResult.Sleep(TimeSpan.FromSeconds(1), context.PersistenceData), false);
        }

        var query = new GetVideoQuery(Data.VideoId, null);
        var video = await query.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (video is null)
        {
            await objectDeletions.QueueAsync(session, [renditionKey], cancellationToken).ConfigureAwait(false);
            return (ExecutionResult.Next(), true);
        }

        if (video.InspectionState != EnumText.ToText(InspectionState.Pending))
        {
            return (ExecutionResult.Next(), false);
        }

        string? playbackKey = null;
        var reason = Data.RejectionReason;
        if (reason is null)
        {
            var url = await objectStore.GetPresignedReadUrlAsync(video.SourceKey, ObjectStore.ProcessingReadLifetime).ConfigureAwait(false);
            try
            {
                if (await preparer.PrepareAsync(url, renditionKey, cancellationToken).ConfigureAwait(false))
                {
                    playbackKey = renditionKey;
                }
                else
                {
                    reason = PreparationFailedReason;
                }
            }
            catch (MediaProcessTimeoutException)
            {
                if (MediaIntakeWorkflow.RetryAfterTimeout(context) is { } retry)
                {
                    return (retry, false);
                }

                await objectStore.AbortMultipartUploadsForKeyAsync(renditionKey, cancellationToken).ConfigureAwait(false);
                reason = MediaIntakeWorkflow.ProcessingTimedOutReason;
            }
        }

        var state = reason is null ? InspectionState.Accepted : InspectionState.Rejected;
        var recorded = await new RecordInspectionCommand(Data.VideoId, state, reason, playbackKey, Data.Properties)
            .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (!recorded && await query.ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
        {
            await objectDeletions.QueueAsync(session, [renditionKey], cancellationToken).ConfigureAwait(false);
            return (ExecutionResult.Next(), true);
        }

        return (ExecutionResult.Next(), false);
    }
}
