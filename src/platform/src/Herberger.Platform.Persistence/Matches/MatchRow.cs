namespace Herberger.Platform.Persistence.Matches;

/// <summary>A match as returned by match queries.</summary>
public sealed record MatchRow
{
    public Guid Id { get; init; }

    public Guid TeamId { get; init; }

    public string Title { get; init; } = string.Empty;

    public DateTimeOffset? KickoffAt { get; init; }

    public string? Notes { get; init; }

    public DateTimeOffset? ArchivedAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; init; }
}
