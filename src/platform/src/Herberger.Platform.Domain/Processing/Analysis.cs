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
/// Workflow stage and failure rules for one analysis request (data-model.md Analysis).
/// </summary>
public static class Analysis
{
    private const string DetectionFailure = "Detection didn't succeed after 3 attempts.";
    private const string RenderingFailure = "Rendering didn't succeed after 3 attempts.";
    private const string FailureNextStep = "Contact a club administrator before requesting another analysis.";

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

    /// <summary>The user-safe reason for an analysis whose job of this kind ran out of attempts.</summary>
    public static string FailureReasonFor(JobKind kind, string? storedCause = null)
    {
        var failure = kind == JobKind.Detection ? DetectionFailure : RenderingFailure;
        var safeCause = JobAttempt.PublicFailureReason(storedCause);
        return safeCause is not null && string.Equals(safeCause, storedCause, StringComparison.Ordinal)
            ? $"{failure} Reason: {safeCause}. {FailureNextStep}"
            : $"{failure} {FailureNextStep}";
    }
}
