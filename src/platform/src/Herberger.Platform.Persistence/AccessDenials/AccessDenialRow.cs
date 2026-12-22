namespace Herberger.Platform.Persistence.AccessDenials;

/// <summary>An <c>app.access_denial</c> row.</summary>
public sealed record AccessDenialRow
{
    public Guid Id { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public string CallerKind { get; init; } = string.Empty;

    public Guid? CallerId { get; init; }

    public string Operation { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;
}
