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
    private const string DetectionFailure = "Detection didn't succeed after 3 attempts.";
    private const string RenderingFailure = "Rendering didn't succeed after 3 attempts.";
    private const string FailureNextStep = "Contact a club administrator before requesting another analysis.";

    public const string DetectionFailedReason = $"{DetectionFailure} {FailureNextStep}";
    public const string RenderingFailedReason = $"{RenderingFailure} {FailureNextStep}";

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
        AnalysisStage.Waiting => [AnalysisStage.Detecting],
        AnalysisStage.Detecting => [AnalysisStage.Waiting],
        AnalysisStage.Rendering => [AnalysisStage.Waiting, AnalysisStage.Detecting, AnalysisStage.Rendering],
        AnalysisStage.Completed => [AnalysisStage.Rendering],
        AnalysisStage.Failed or AnalysisStage.Withdrawn => [AnalysisStage.Waiting, AnalysisStage.Detecting, AnalysisStage.Rendering],
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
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
    public static string FailureReasonFor(JobKind kind, string? storedCause = null)
    {
        var failure = kind == JobKind.Detection ? DetectionFailure : RenderingFailure;
        var safeCause = JobAttempt.PublicFailureReason(storedCause);
        return safeCause is not null && string.Equals(safeCause, storedCause, StringComparison.Ordinal)
            ? $"{failure} Reason: {safeCause}. {FailureNextStep}"
            : $"{failure} {FailureNextStep}";
    }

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
