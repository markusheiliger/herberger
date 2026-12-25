namespace Herberger.Platform.Domain.Media;

/// <summary>What inspection records about a video (FR-024).</summary>
public sealed record MediaProperties(
    string Container,
    string? VideoCodec,
    string? AudioCodec,
    long? DurationMs,
    int? Width,
    int? Height,
    double? FrameRate,
    long? SizeBytes = null);
