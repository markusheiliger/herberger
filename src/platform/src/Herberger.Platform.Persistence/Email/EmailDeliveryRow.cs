namespace Herberger.Platform.Persistence.Email;

/// <summary>An <c>app.email_delivery</c> row.</summary>
public sealed record EmailDeliveryRow
{
    public Guid Id { get; init; }

    public string Template { get; init; } = string.Empty;

    public string Recipient { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public int AttemptCount { get; init; }

    public DateTimeOffset? NextAttemptAt { get; init; }

    public DateTimeOffset? SendingUntil { get; init; }

    public string? LastError { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? SentAt { get; init; }
}
