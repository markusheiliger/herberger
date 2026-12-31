using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>A Staff Manager registration (data-model.md Staff Manager Registration). The secret hash stays in the database.</summary>
public sealed record StaffManagerRow
{
    public Guid Id { get; init; }

    public string DisplayName { get; init; } = string.Empty;

    public string ContactEmail { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public Guid RegisteredBy { get; init; }

    public DateTimeOffset RegisteredAt { get; init; }

    public Guid? RevokedBy { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }

    public string? SettlementStatus { get; init; }
}

/// <summary>A job (data-model.md Job).</summary>
public sealed record JobRow
{
    public Guid Id { get; init; }

    public Guid AnalysisId { get; init; }

    public string Kind { get; init; } = string.Empty;

    public decimal RequiredCpuCores { get; init; }

    public int RequiredMemoryMib { get; init; }

    public bool RequiresGpu { get; init; }

    public string State { get; init; } = string.Empty;

    public int AttemptCount { get; init; }

    public int MaxAttempts { get; init; }

    public string? FailureReason { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; init; }

    public Job ToJob() => Job.Restore(
        Id,
        AnalysisId,
        EnumText.Parse<JobKind>(Kind),
        new ResourceNeeds(RequiredCpuCores, RequiredMemoryMib, RequiresGpu),
        EnumText.Parse<JobState>(State),
        AttemptCount,
        FailureReason);
}

/// <summary>A job attempt (data-model.md Job Attempt) with its job's kind and analysis. The credential hash stays in the database.</summary>
public sealed record JobAttemptRow
{
    public Guid Id { get; init; }

    public Guid JobId { get; init; }

    public int AttemptNumber { get; init; }

    public Guid ManagerId { get; init; }

    public DateTimeOffset ClaimedAt { get; init; }

    public DateTimeOffset? LastProgressAt { get; init; }

    public short? ProgressPercent { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    public string? Result { get; init; }

    public string? FailureReason { get; init; }

    public string? OutcomePayload { get; init; }

    public string JobKind { get; init; } = string.Empty;

    public Guid AnalysisId { get; init; }

    public string TraceId { get; init; } = string.Empty;

    public string? LogObjectKey { get; init; }

    public bool ManagerActive { get; init; }

    public bool AnalysisWithdrawn { get; init; }

    public DateTimeOffset ClaimExpiresAt => JobAttempt.ExpiresAt(ClaimedAt, LastProgressAt);
}

/// <summary>An input a job may read.</summary>
public sealed record JobInputRow
{
    public Guid InputId { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string ObjectKey { get; init; } = string.Empty;

    public string ContentType { get; init; } = string.Empty;

    public long? SizeBytes { get; init; }
}

/// <summary>An attempt that just ended, and its job.</summary>
public sealed record EndedAttempt(Guid AttemptId, Guid JobId);
