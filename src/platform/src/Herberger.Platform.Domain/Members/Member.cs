using System.Net.Mail;
using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Members;

/// <summary>
/// A person with an account in the club (data-model.md Member). Every member can coach the teams they are
/// assigned to; <see cref="IsAdministrator"/> additionally grants the Management Web UI (FR-004).
/// </summary>
public sealed class Member
{
    public const int DisplayNameMaxLength = 120;

    public required Guid Id { get; init; }

    public required string Email { get; set; }

    public required string DisplayName { get; set; }

    public bool IsAdministrator { get; set; }

    public MemberStatus Status { get; set; }

    public string? PasswordHash { get; set; }

    public required string SecurityStamp { get; set; }

    public bool NotificationEmailsEnabled { get; set; } = true;

    public int AccessFailedCount { get; set; }

    public DateTimeOffset? LockoutEnd { get; set; }

    public Guid? InvitedBy { get; set; }

    public DateTimeOffset InvitedAt { get; set; }

    public DateTimeOffset? ActivatedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public int Version { get; set; } = 1;

    /// <summary>Whether the member currently counts as an active administrator for FR-012.</summary>
    public bool IsActiveAdministrator => Status == MemberStatus.Active && IsAdministrator;

    /// <summary>Creates an invited member (FR-008).</summary>
    public static Result<Member> Invite(
        string email, string displayName, bool isAdministrator, Guid? invitedBy, TimeProvider time, Guid? creationId = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        var error = ValidateEmail(email) ?? ValidateDisplayName(displayName);
        if (error is not null)
        {
            return Result.Failure<Member>(error);
        }

        return Result.Success<Member>(new Member
        {
            Id = creationId ?? Ids.New(time),
            Email = email.Trim(),
            DisplayName = displayName.Trim(),
            IsAdministrator = isAdministrator,
            Status = MemberStatus.Invited,
            SecurityStamp = NewSecurityStamp(),
            InvitedBy = invitedBy,
            InvitedAt = time.GetUtcNow(),
        });
    }

    /// <summary><c>invited → active</c>: the member accepted the invitation and set a password.</summary>
    public Result Activate(string passwordHash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(passwordHash);
        if (Status != MemberStatus.Invited)
        {
            return Result.Failure(DomainError.Conflict("This invitation has already been used or withdrawn. Ask an administrator for a new one."));
        }

        Status = MemberStatus.Active;
        PasswordHash = passwordHash;
        ActivatedAt = now;
        SecurityStamp = NewSecurityStamp();
        return Result.Success();
    }

    /// <summary>
    /// <c>invited → revoked</c> or <c>active → revoked</c>. Revocation takes effect on the member's next request
    /// because the security stamp changes (FR-008).
    /// </summary>
    public Result Revoke(DateTimeOffset now, int activeAdministratorCount)
    {
        if (Status == MemberStatus.Revoked)
        {
            return Result.Failure(DomainError.Conflict("This member's access is already revoked. Invite them again to restore it."));
        }

        if (WouldRemoveLastAdministrator(activeAdministratorCount))
        {
            return Result.Failure(DomainError.LastAdministrator());
        }

        Status = MemberStatus.Revoked;
        RevokedAt = now;
        SecurityStamp = NewSecurityStamp();
        return Result.Success();
    }

    /// <summary><c>revoked → invited</c>: an administrator invites the member again.</summary>
    public Result Reinvite(Guid invitedBy, DateTimeOffset now)
    {
        if (Status != MemberStatus.Revoked)
        {
            return Result.Failure(DomainError.Conflict("This member still has access. Only members whose access was revoked can be invited again."));
        }

        Status = MemberStatus.Invited;
        InvitedBy = invitedBy;
        InvitedAt = now;
        ActivatedAt = null;
        RevokedAt = null;
        PasswordHash = null;
        AccessFailedCount = 0;
        LockoutEnd = null;
        SecurityStamp = NewSecurityStamp();
        return Result.Success();
    }

    /// <summary>Grants or removes administrator access; the last active administrator keeps it (FR-012).</summary>
    public Result SetAdministratorAccess(bool isAdministrator, int activeAdministratorCount)
    {
        if (IsAdministrator == isAdministrator)
        {
            return Result.Success();
        }

        /// <summary>Replaces an active member's password and invalidates their sessions.</summary>
        public Result ChangePassword(string passwordHash)
        {
            ArgumentException.ThrowIfNullOrEmpty(passwordHash);
            if (Status != MemberStatus.Active)
            {
                return Result.Failure(DomainError.Conflict("Only active members can change their password."));
            }

            PasswordHash = passwordHash;
            SecurityStamp = NewSecurityStamp();
            AccessFailedCount = 0;
            LockoutEnd = null;
            return Result.Success();
        }

        if (!isAdministrator && WouldRemoveLastAdministrator(activeAdministratorCount))
        {
            return Result.Failure(DomainError.LastAdministrator());
        }

        IsAdministrator = isAdministrator;
        SecurityStamp = NewSecurityStamp();
        return Result.Success();
    }

    /// <summary>True when this member is the only active administrator, so losing access would break FR-012.</summary>
    public bool WouldRemoveLastAdministrator(int activeAdministratorCount) =>
        IsActiveAdministrator && activeAdministratorCount <= 1;

    public static DomainError? ValidateDisplayName(string? displayName) =>
        TextRules.RequireLength(displayName, 1, DisplayNameMaxLength, "The display name");

    public static DomainError? ValidateEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !MailAddress.TryCreate(email.Trim(), out var parsed)
            || !string.Equals(parsed.Address, email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return DomainError.Validation("Enter a valid email address, for example coach@example.org.");
        }

        return null;
    }

    public static string NewSecurityStamp() => Guid.NewGuid().ToString("N");
}
