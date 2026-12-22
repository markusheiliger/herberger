using Herberger.Platform.Domain.Members;

namespace Herberger.Platform.Domain.Notifications;

/// <summary>
/// Who receives which notification email (FR-038a, FR-038b). Member settings filter member recipients only; the
/// revocation email goes to the registration's contact address regardless of any member's settings.
/// </summary>
public static class NotificationRules
{
    /// <summary>A job ran out of attempts: every active administrator who has notification emails on.</summary>
    public static IReadOnlyList<Member> JobFailedRecipients(IEnumerable<Member> members) =>
        members?.Where(m => m.Status == MemberStatus.Active && m.IsAdministrator && m.NotificationEmailsEnabled).ToList()
            ?? throw new ArgumentNullException(nameof(members));

    /// <summary>A Staff Manager registration was revoked: its registered contact address.</summary>
    public static string ManagerRevokedRecipient(string contactEmail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contactEmail);
        return contactEmail;
    }

    /// <summary>
    /// An analysis completed or finally failed: only the coach who requested it, and only while they are active,
    /// have notification emails on and still coach the match's team (FR-038a, FR-038b). Returns null when nobody
    /// is emailed.
    /// </summary>
    public static Member? AnalysisOutcomeRecipient(Member? requester, bool stillCoachesTeam) =>
        requester is { Status: MemberStatus.Active, NotificationEmailsEnabled: true } && stillCoachesTeam ? requester : null;
}
