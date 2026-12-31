using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Processing;

/// <summary>data-model.md Analysis.stage.</summary>
public enum AnalysisStage
{
    Waiting,
    Detecting,
    Rendering,
    Completed,
    Failed,
    Withdrawn,
}

/// <summary>
/// One analysis request for one video (data-model.md Analysis). <c>waiting → detecting</c> when a detection attempt
/// is claimed, back to <c>waiting</c> when it is retried, <c>→ rendering → completed</c>; any non-final stage can
/// become <c>failed</c> (a job ran out of attempts) or <c>withdrawn</c>. Every change records
/// <see cref="StageChangedAt"/>, which coaches see (FR-033).
/// </summary>
public sealed class Analysis
{
    public const string DetectionFailedReason = "Detection didn't succeed after 3 attempts. The club's administrators were notified.";
    public const string RenderingFailedReason = "Rendering the results didn't succeed after 3 attempts. The club's administrators were notified.";

    public required Guid Id { get; init; }

    public required Guid VideoId { get; init; }

    public required Guid RequestedBy { get; init; }

    public AnalysisStage Stage { get; private set; } = AnalysisStage.Waiting;

    public DateTimeOffset StageChangedAt { get; private set; }

    public string? FailureReason { get; private set; }

    public bool IsFinal => IsFinalStage(Stage);

    public static bool IsFinalStage(AnalysisStage stage) => stage is AnalysisStage.Completed or AnalysisStage.Failed or AnalysisStage.Withdrawn;

    /// <summary>Only an accepted video that wasn't deleted can be analysed (FR-025).</summary>
    public static Result<Analysis> Request(Guid id, Guid videoId, Guid requestedBy, bool videoMayBeAnalysed, DateTimeOffset now) =>
        videoMayBeAnalysed
            ? Result.Success(new Analysis { Id = id, VideoId = videoId, RequestedBy = requestedBy, StageChangedAt = now })
            : Result.Failure<Analysis>(DomainError.Conflict("Only an accepted video can be analysed. Wait until the video is accepted."));

    public static Analysis Restore(Guid id, Guid videoId, Guid requestedBy, AnalysisStage stage, DateTimeOffset stageChangedAt, string? failureReason) =>
        new() { Id = id, VideoId = videoId, RequestedBy = requestedBy, Stage = stage, StageChangedAt = stageChangedAt, FailureReason = failureReason };

    /// <summary>The stages from which <paramref name="target"/> may be reached.</summary>
    public static IReadOnlyList<AnalysisStage> SourcesOf(AnalysisStage target) => target switch
    {
        AnalysisStage.Waiting => [AnalysisStage.Detecting, AnalysisStage.Rendering],
        AnalysisStage.Detecting => [AnalysisStage.Waiting],
        AnalysisStage.Rendering => [AnalysisStage.Waiting, AnalysisStage.Detecting, AnalysisStage.Rendering],
        AnalysisStage.Completed => [AnalysisStage.Rendering],
        _ => [AnalysisStage.Waiting, AnalysisStage.Detecting, AnalysisStage.Rendering],
    };

    public Result MoveTo(AnalysisStage target, DateTimeOffset now) =>
        target is AnalysisStage.Failed
            ? Result.Failure(DomainError.Validation("A failed analysis needs a reason."))
            : Change(target, null, now);

    public Result Fail(string reason, DateTimeOffset now) =>
        string.IsNullOrWhiteSpace(reason)
            ? Result.Failure(DomainError.Validation("A failed analysis needs a reason."))
            : Change(AnalysisStage.Failed, reason, now);

    public Result Withdraw(DateTimeOffset now) => Change(AnalysisStage.Withdrawn, null, now);

    /// <summary>The user-safe reason for an analysis whose job of this kind ran out of attempts.</summary>
    public static string FailureReasonFor(JobKind kind, string? cause = null) => cause switch
    {
        JobAttempt.ResourceNeedsUnmetReason => "The Staff Manager couldn't provide the resources for this step. Ask a club administrator to check the available Staff Managers.",
        JobAttempt.ExpiredReason => "The Staff Manager stopped reporting progress. Ask a club administrator to check that the Staff Manager is running and connected.",
        JobAttempt.RevokedReason => "The Staff Manager's access was revoked. Ask a club administrator to check that another Staff Manager is available.",
        JobAttempt.ReleasedReason => "The Staff Manager released the job before finishing. Ask a club administrator to check the available Staff Managers.",
        _ => kind == JobKind.Detection ? DetectionFailedReason : RenderingFailedReason,
    };

    private Result Change(AnalysisStage target, string? reason, DateTimeOffset now)
    {
        if (!SourcesOf(target).Contains(Stage))
        {
            return Result.Failure(DomainError.Conflict(IsFinal ? "This analysis has already finished." : $"An analysis can't go from {Stage} to {target}."));
        }

        if (Stage != target)
        {
            StageChangedAt = now;
        }

        Stage = target;
        FailureReason = reason;
        return Result.Success();
    }
}
