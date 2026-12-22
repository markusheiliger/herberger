namespace Herberger.Platform.Persistence.Videos;

/// <summary>A video as returned by video queries. The object-store keys stay inside the Platform.</summary>
public sealed record VideoRow
{
    public Guid Id { get; init; }

    public Guid MatchId { get; init; }

    public Guid UploadedBy { get; init; }

    public string OriginalFileName { get; init; } = string.Empty;

    public string SourceKey { get; init; } = string.Empty;

    public string? PlaybackKey { get; init; }

    public string InspectionState { get; init; } = string.Empty;

    public string? RejectionReason { get; init; }

    public string? Container { get; init; }

    public string? VideoCodec { get; init; }

    public string? AudioCodec { get; init; }

    public long? DurationMs { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FrameRate { get; init; }

    public long SizeBytes { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? DeletedAt { get; init; }

    public int Version { get; init; }

    /// <summary>Filled by <see cref="ListVideosQuery"/> for administrators.</summary>
    public string? MatchTitle { get; init; }

    /// <summary>Filled by <see cref="ListVideosQuery"/> for administrators.</summary>
    public string? TeamName { get; init; }
}
