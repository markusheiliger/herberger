namespace Herberger.Platform.Domain.Processing;

/// <summary>data-model.md JobAttempt.result. Null while the attempt runs.</summary>
public enum AttemptResult
{
    Succeeded,
    Failed,
    Expired,
    Withdrawn,
}

/// <summary>
/// The rules for one claim of a job (data-model.md Job Attempt): a claim expires 5 minutes after the last progress
/// report, or after the claim when nothing was reported (FR-030); an outcome with unmet resource needs is a
/// failure (FR-028a).
/// </summary>
public static class JobAttempt
{
    public static readonly TimeSpan ClaimLifetime = TimeSpan.FromMinutes(5);

    public const string ReleasedReason = "released by Manager";
    public const string ExpiredReason = "no progress for 5 minutes";
    public const string RevokedReason = "the Staff Manager was revoked";
    public const string ResourceNeedsUnmetReason = "the Staff Manager couldn't provide the declared resources";
    public const string DefaultFailureReason = "the job reported a failure; check the Staff Manager's logs";

    public static DateTimeOffset ExpiresAt(DateTimeOffset claimedAt, DateTimeOffset? lastProgressAt) =>
        (lastProgressAt ?? claimedAt) + ClaimLifetime;

    public static bool IsExpired(DateTimeOffset claimedAt, DateTimeOffset? lastProgressAt, DateTimeOffset now) =>
        now >= ExpiresAt(claimedAt, lastProgressAt);

    /// <summary>The attempt's result for a reported outcome; unmet resource needs always count as a failure.</summary>
    public static AttemptResult ResultOf(bool reportedSuccess, bool resourceNeedsUnmet) =>
        reportedSuccess && !resourceNeedsUnmet ? AttemptResult.Succeeded : AttemptResult.Failed;

    /// <summary>The user-safe reason stored for a failed outcome.</summary>
    public static string FailureReasonOf(bool resourceNeedsUnmet) =>
        resourceNeedsUnmet ? ResourceNeedsUnmetReason : DefaultFailureReason;

    /// <summary>Prevents historical Staff diagnostics from being exposed, even when stored by an older Platform.</summary>
    public static string? PublicFailureReason(string? storedReason) => storedReason switch
    {
        null or ReleasedReason or ExpiredReason or RevokedReason or ResourceNeedsUnmetReason or DefaultFailureReason => storedReason,
        _ => DefaultFailureReason,
    };
}
