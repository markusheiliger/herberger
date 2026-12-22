namespace Herberger.Platform.Persistence.Teams;

/// <summary>A team as returned by team queries, with the IDs of the members who coach it.</summary>
public sealed record TeamRow
{
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public DateTimeOffset? ArchivedAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; init; }

    public Guid[] CoachIds { get; init; } = [];
}
