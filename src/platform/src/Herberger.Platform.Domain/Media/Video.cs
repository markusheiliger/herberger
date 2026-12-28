namespace Herberger.Platform.Domain.Media;

/// <summary>Metadata for newly uploaded match footage, before inspection (data-model.md Video).</summary>
public sealed class Video
{
    public required Guid Id { get; init; }

    public required Guid MatchId { get; init; }

    public required Guid UploadedBy { get; init; }

    public required string OriginalFileName { get; init; }

    public required string SourceKey { get; init; }

    public long SizeBytes { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
