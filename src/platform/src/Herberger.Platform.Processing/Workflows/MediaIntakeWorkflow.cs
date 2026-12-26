using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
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

/// <summary>
/// Reads the video's properties with ffprobe and decides whether it is acceptable. Sanitized source read failures
/// escape to the retry policy without changing the pending inspection.
/// </summary>
public sealed class InspectVideoStep(PlatformDatabase database, MediaInspector inspector, IOptions<MediaLimits> limits)
    : StepBodyAsync
{
    public const string MetadataTooLargeReason =
        "The video contains too much metadata to inspect. Import it through the Client so it can be converted, then upload it again.";

    internal const string InspectionTimeoutReason =
        "The video took too long to inspect. Import it through the Client so it can be converted, then upload it again.";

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

        (MediaProperties? Properties, bool OutputLimitExceeded) inspection;
        try
        {
            inspection = await inspector.InspectAsync(video.SourceKey, cancellationToken).ConfigureAwait(false);
        }
        catch (MediaSourceRead.MediaToolTimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Data.Properties = null;
            Data.RejectionReason = InspectionTimeoutReason;
            return ExecutionResult.Next();
        }

        Data.Properties = inspection.Properties;
        Data.RejectionReason = Data.Properties is null
            ? (inspection.OutputLimitExceeded ? MetadataTooLargeReason : MediaAcceptance.UnreadableReason)
            : MediaAcceptance.Evaluate(Data.Properties, limits.Value);
        return ExecutionResult.Next();
    }
}

/// <summary>
/// Prepares the playback rendition. Source and scratch I/O failures escape to the workflow retry policy
/// without recording a rejection, so the same upload stays pending.
/// </summary>
public sealed class FinishIntakeStep(PlatformDatabase database, ObjectStore objectStore, MediaPreparer preparer, TimeProvider time) : StepBodyAsync
{
    public const string PreparationFailedReason =
        "The video could not be prepared for playback. Import it through the Client so it can be converted, then upload it again.";

    internal const string PreparationTimeoutReason =
        "The video took too long to prepare for playback. Import it through the Client so it can be converted, then upload it again.";

    internal static readonly TimeSpan MultipartCleanupDelay = TimeSpan.FromMinutes(5);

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
            if (video is null || video.InspectionState != "pending")
            {
                return ExecutionResult.Next();
            }

            var url = await MediaSourceRead.PresignAsync(objectStore, video.SourceKey, "playback preparation", cancellationToken).ConfigureAwait(false);
            try
            {
                if (await preparer.PrepareAsync(url, StorePlaybackAsync, cancellationToken).ConfigureAwait(false))
                {
                    return ExecutionResult.Next();
                }

                reason = PreparationFailedReason;
            }
            catch (MediaSourceRead.MediaToolTimeoutException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reason = PreparationTimeoutReason;
            }
        }

        await database.WriteAsync(
            s => new RecordInspectionCommand(Data.VideoId, InspectionState.Rejected, reason, null, Data.Properties).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return ExecutionResult.Next();
    }

    internal async Task StorePlaybackAsync(Stream file, CancellationToken cancellationToken)
    {
        var key = MediaIntakeWorkflow.PlaybackKey(Data.VideoId);
        var multipart = ObjectStore.RequiresMultipartRendition(file.Length);
        if (multipart)
        {
            // Commit the intent before S3 can allocate parts, even if the upload or its database write fails.
            await database.WriteAsync(s => UploadCreationQueue.EnsureAsync(s, key, time.GetUtcNow() + MultipartCleanupDelay, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        await database.WriteAsync(async session =>
        {
            // Cleanup and the object write serialize without locking the video row during the upload.
            await MediaCleanupQueue.LockObjectAsync(session, key, cancellationToken).ConfigureAwait(false);
            var video = await new GetVideoQuery(Data.VideoId, null).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            if (video is null || video.InspectionState != "pending")
            {
                return;
            }

            if (multipart && await UploadCreationQueue.LockAsync(session, key, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new InvalidOperationException("The rendition upload intent was already reconciled. Retry preparing the rendition.");
            }

            // An unconfirmed write rolls back this transaction and releases its locks for retry and cleanup.
            // The separately committed multipart intent only aborts unfinished uploads, never the object.
            try
            {
                await objectStore.PutRenditionAsync(key, file, MediaPreparer.PlaybackContentType, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Workflow Core logs and persists step exceptions, so only the safe summary can escape this write.
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                cancellationToken.ThrowIfCancellationRequested();
                var message = $"Playback rendition storage failed and will be retried: {StorageFailure.Describe(ex)}";
                if (ex is TimeoutException)
                {
                    throw new TimeoutException(message);
                }

                throw new IOException(message);
            }

            await new RecordInspectionCommand(Data.VideoId, InspectionState.Accepted, null, key, Data.Properties)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            // A successful retry can still leave an earlier multipart upload to reconcile for the same key.
        }, cancellationToken).ConfigureAwait(false);
    }
}
