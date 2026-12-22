using Herberger.Platform.Domain.Members;

namespace Herberger.Platform.Domain.Authorization;

/// <summary>
/// The Authorization Rules table of data-model.md. Every check runs before club data is read (FR-003).
/// </summary>
public static class AccessPolicy
{
    /// <summary>All Management operations: an active member with administrator access.</summary>
    public static bool MayAdminister(MemberStatus status, bool isAdministrator) =>
        status == MemberStatus.Active && isAdministrator;

    /// <summary>Client endpoints: any active member, administrators included, with no extra access (FR-004).</summary>
    public static bool MayUseClient(MemberStatus status) => status == MemberStatus.Active;

    /// <summary>A member reaches a team on Client endpoints only when assigned to it and it isn't archived.</summary>
    public static bool MayAccessTeam(bool isAssigned, bool teamArchived) => isAssigned && !teamArchived;

    /// <summary>Matches, videos, analyses and artifacts follow their team, and are hidden when archived or deleted.</summary>
    public static bool MayAccessTeamContent(bool isAssigned, bool teamArchived, bool contentHidden) =>
        MayAccessTeam(isAssigned, teamArchived) && !contentHidden;
}
