using Herberger.Platform.Domain.Members;

namespace Herberger.Platform.Domain.Authorization;

/// <summary>
/// Member-level access checks from data-model.md (FR-003). Resource scope is enforced by persistence queries.
/// </summary>
public static class AccessPolicy
{
    /// <summary>All Management operations: an active member with administrator access.</summary>
    public static bool MayAdminister(MemberStatus status, bool isAdministrator) =>
        status == MemberStatus.Active && isAdministrator;

    /// <summary>Client endpoints: any active member, administrators included, with no extra access (FR-004).</summary>
    public static bool MayUseClient(MemberStatus status) => status == MemberStatus.Active;
}
