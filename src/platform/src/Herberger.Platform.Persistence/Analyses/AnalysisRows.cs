using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>An analysis (data-model.md Analysis) with the names of its video, match, team and requesting member.</summary>
public sealed record AnalysisRow
{
    public Guid Id { get; init; }

    public Guid VideoId { get; init; }

    public Guid RequestedBy { get; init; }

    public string? WorkflowInstanceId { get; init; }

    public string Stage { get; init; } = string.Empty;

    public DateTimeOffset StageChangedAt { get; init; }

    public string? FailureReason { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid MatchId { get; init; }

    public Guid TeamId { get; init; }

    public string MatchTitle { get; init; } = string.Empty;

    public string TeamName { get; init; } = string.Empty;

    public string VideoFileName { get; init; } = string.Empty;

    public string RequestedByName { get; init; } = string.Empty;

    public Analysis ToAnalysis() =>
        Analysis.Restore(Id, VideoId, RequestedBy, EnumText.Parse<AnalysisStage>(Stage), StageChangedAt, FailureReason);
}

/// <summary>A stored processing result (data-model.md Artifact). The object key stays inside the Platform.</summary>
public sealed record ArtifactRow
{
    public Guid Id { get; init; }

    public Guid AnalysisId { get; init; }

    public Guid JobAttemptId { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string ObjectKey { get; init; } = string.Empty;

    public string ContentType { get; init; } = string.Empty;

    public long SizeBytes { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? DeletedAt { get; init; }

    public int Version { get; init; }
}

/// <summary>What the outcome email of an analysis needs.</summary>
public sealed record AnalysisNotification(Member? Requester, bool StillCoachesTeam, string VideoName, string MatchTitle, string TeamName);
