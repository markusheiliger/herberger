using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;

namespace Herberger.Platform.Persistence.Members;

/// <summary>The <c>app.member</c> row as Dapper reads it.</summary>
public sealed record MemberRow
{
    public Guid Id { get; init; }

    public string Email { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public bool IsAdministrator { get; init; }

    public string Status { get; init; } = string.Empty;

    public string? PasswordHash { get; init; }

    public string SecurityStamp { get; init; } = string.Empty;

    public bool NotificationEmailsEnabled { get; init; }

    public int AccessFailedCount { get; init; }

    public DateTimeOffset? LockoutEnd { get; init; }

    public Guid? InvitedBy { get; init; }

    public DateTimeOffset InvitedAt { get; init; }

    public DateTimeOffset? ActivatedAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public int Version { get; init; }

    public Member ToMember() => new()
    {
        Id = Id,
        Email = Email,
        DisplayName = DisplayName,
        IsAdministrator = IsAdministrator,
        Status = EnumText.Parse<MemberStatus>(Status),
        PasswordHash = PasswordHash,
        SecurityStamp = SecurityStamp,
        NotificationEmailsEnabled = NotificationEmailsEnabled,
        AccessFailedCount = AccessFailedCount,
        LockoutEnd = LockoutEnd,
        InvitedBy = InvitedBy,
        InvitedAt = InvitedAt,
        ActivatedAt = ActivatedAt,
        RevokedAt = RevokedAt,
        Version = Version,
    };
}
