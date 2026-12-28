using Herberger.Platform.Domain.Members;

namespace Herberger.Platform.Domain.Notifications;

/// <summary>
/// Recipients for analysis outcome and Staff Manager revocation emails (FR-038a, FR-038b).
/// </summary>
public static class NotificationRules
{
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
