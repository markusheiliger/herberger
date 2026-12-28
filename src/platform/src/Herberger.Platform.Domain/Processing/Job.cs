using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Processing;

public enum JobKind
{
    Detection,
    Render,
}

/// <summary>data-model.md Job.state.</summary>
public enum JobState
{
    Available,
    Claimed,
    Succeeded,
    Failed,
    Withdrawn,
}

/// <summary>What happened to the job when one of its attempts ended.</summary>
public enum JobSettlement
{
    /// <summary>The job succeeded.</summary>
    Succeeded,

    /// <summary>The attempt failed or expired; the job can be claimed again.</summary>
    Retry,

    /// <summary>The attempt failed or expired on the last allowed attempt; administrators are emailed (FR-038a).</summary>
    FinalFailure,

    /// <summary>The job was withdrawn with its analysis.</summary>
    Withdrawn,

    /// <summary>The job was no longer claimed, for example because it was already withdrawn.</summary>
    Unchanged,
}

/// <summary>
/// One unit of work within an analysis (data-model.md Job). <c>available → claimed</c> by exactly one claimant;
/// <c>claimed → succeeded</c>; <c>claimed → available</c> after a failed or expired attempt while fewer than
/// <see cref="MaxAttempts"/> attempts were made; otherwise <c>claimed → failed</c>; <c>available</c> or
/// <c>claimed → withdrawn</c> (FR-030).
/// </summary>
public sealed class Job
{
    public const int MaxAttempts = 3;

    public required Guid Id { get; init; }

    public required Guid AnalysisId { get; init; }

    public required JobKind Kind { get; init; }

    public required ResourceNeeds Needs { get; init; }

    public JobState State { get; private set; } = JobState.Available;

    public int AttemptCount { get; private set; }

    public string? FailureReason { get; private set; }

    public bool IsFinal => State is JobState.Succeeded or JobState.Failed or JobState.Withdrawn;

    /// <summary>The artifact kind this job produces.</summary>
    public string ArtifactKind => ArtifactKindOf(Kind);

    public static string ArtifactKindOf(JobKind kind) => kind == JobKind.Detection ? "detection-results" : "overlay-video";

    /// <summary>The content type an artifact of this kind is stored and served as (contracts/client-api.md § Analyses).</summary>
    public static string ArtifactContentTypeOf(string artifactKind) => artifactKind == "detection-results" ? "application/json" : "video/mp4";

    public static Job Restore(Guid id, Guid analysisId, JobKind kind, ResourceNeeds needs, JobState state, int attemptCount, string? failureReason)
    {
        if (attemptCount is < 0 or > MaxAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(attemptCount));
        }

        return new Job
        {
            Id = id,
            AnalysisId = analysisId,
            Kind = kind,
            Needs = needs,
            State = state,
            AttemptCount = attemptCount,
            FailureReason = failureReason,
        };
    }

    /// <summary>Claims the job and returns the new attempt's number.</summary>
    public Result<int> Claim()
    {
        if (State != JobState.Available || AttemptCount >= MaxAttempts)
        {
            return Result.Failure<int>(DomainError.Conflict("This job was already claimed or is no longer available."));
        }

        State = JobState.Claimed;
        AttemptCount++;
        return Result.Success(AttemptCount);
    }

    /// <summary>Applies the end of the current attempt.</summary>
    public JobSettlement EndAttempt(AttemptResult result, string? failureReason)
    {
        if (State != JobState.Claimed)
        {
            return JobSettlement.Unchanged;
        }

        switch (result)
        {
            case AttemptResult.Succeeded:
                State = JobState.Succeeded;
                FailureReason = null;
                return JobSettlement.Succeeded;
            case AttemptResult.Withdrawn:
                State = JobState.Withdrawn;
                return JobSettlement.Withdrawn;
            case AttemptResult.Failed:
            case AttemptResult.Expired:
                FailureReason = failureReason;
                if (AttemptCount >= MaxAttempts)
                {
                    State = JobState.Failed;
                    return JobSettlement.FinalFailure;
                }

                State = JobState.Available;
                return JobSettlement.Retry;
            default:
                throw new ArgumentOutOfRangeException(nameof(result));
        }
    }

    public Result Withdraw()
    {
        if (State is not (JobState.Available or JobState.Claimed))
        {
            return Result.Failure(DomainError.Conflict("This job has already finished."));
        }

        State = JobState.Withdrawn;
        return Result.Success();
    }
}
