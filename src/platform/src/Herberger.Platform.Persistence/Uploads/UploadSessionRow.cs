namespace Herberger.Platform.Persistence.Uploads;

/// <summary>An upload session (data-model.md Upload Session). The keys and the S3 upload ID never leave the Platform.</summary>
public sealed record UploadSessionRow
{
    public Guid Id { get; init; }

    public string Purpose { get; init; } = string.Empty;

    public Guid? OwnerMemberId { get; init; }

    public Guid? OwnerJobAttemptId { get; init; }

    public Guid? MatchId { get; init; }

    public string FileName { get; init; } = string.Empty;

    public string ContentType { get; init; } = string.Empty;

    public string TargetKey { get; init; } = string.Empty;

    public string S3UploadId { get; init; } = string.Empty;

    public long DeclaredSize { get; init; }

    public long PartSize { get; init; }

    public int PartCount { get; init; }

    public string Status { get; init; } = string.Empty;

    public Guid? ResultId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset LastActivityAt { get; init; }

    public bool IsArtifactForAttempt(Guid attemptId) =>
        Purpose == "artifact" && OwnerJobAttemptId == attemptId;

    /// <summary>The expected size of a part: every part is full except the last.</summary>
    public long ExpectedPartSize(int partNumber) =>
        partNumber < PartCount ? PartSize : DeclaredSize - (PartSize * (PartCount - 1));
}

/// <summary>A received part.</summary>
public sealed record UploadPartRow(int PartNumber, string Etag, long SizeBytes);
