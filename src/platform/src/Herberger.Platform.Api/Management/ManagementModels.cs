using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Api.Management;

/// <summary>A member as administrators see it. Never includes the password hash or security stamp.</summary>
public sealed record MemberResponse(
    Guid Id,
    string Email,
    string DisplayName,
    bool IsAdministrator,
    string Status,
    DateTimeOffset InvitedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? RevokedAt,
    int Version)
{
    public static MemberResponse From(Member member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return new(member.Id, member.Email, member.DisplayName, member.IsAdministrator, EnumText.ToText(member.Status),
            member.InvitedAt, member.ActivatedAt, member.RevokedAt, member.Version);
    }

    public static MemberResponse From(MemberRow row) => From(row?.ToMember() ?? throw new ArgumentNullException(nameof(row)));
}

/// <summary>The signed-in member (<c>GET /me</c>).</summary>
public sealed record MeResponse(Guid Id, string Email, string DisplayName, bool IsAdministrator, bool NotificationEmailsEnabled)
{
    public static MeResponse From(Member member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return new(member.Id, member.Email, member.DisplayName, member.IsAdministrator, member.NotificationEmailsEnabled);
    }
}

public sealed record TeamResponse(
    Guid Id, string Name, bool Archived, DateTimeOffset? ArchivedAt, DateTimeOffset CreatedAt, IReadOnlyList<Guid> CoachIds, int Version)
{
    public static TeamResponse From(TeamRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Name, row.ArchivedAt is not null, row.ArchivedAt, row.CreatedAt, row.CoachIds, row.Version);
    }
}

public sealed record EmailDeliveryResponse(
    Guid Id, string Template, string Recipient, string Status, int AttemptCount, string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? SentAt)
{
    public static EmailDeliveryResponse From(EmailDeliveryRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Template, row.Recipient, row.Status, row.AttemptCount, row.LastError, row.CreatedAt, row.SentAt);
    }
}

public sealed record AccessDenialResponse(Guid Id, DateTimeOffset OccurredAt, string CallerKind, Guid? CallerId, string Operation, string Reason)
{
    public static AccessDenialResponse From(AccessDenialRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.OccurredAt, row.CallerKind, row.CallerId, row.Operation, row.Reason);
    }
}

/// <summary>The recorded delivery status of one retry.</summary>
public sealed record EmailRetryReceiptResponse(string Status);

public sealed record SignInRequest(string? Email, string? Password);

public sealed record PasswordRequest(string? Password);

public sealed record RecoveryRequest(string? Email);

public sealed record InviteMemberRequest(string? Email, string? DisplayName, bool IsAdministrator, Guid? CreationId);

public sealed record UpdateMemberRequest(bool IsAdministrator);

public sealed record TeamNameRequest(string? Name);

public sealed record CreateTeamRequest(string? Name, Guid? CreationId);

public sealed record SetCoachesRequest(IReadOnlyList<Guid>? MemberIds);

public sealed record NotificationSettingsRequest(bool Enabled);
