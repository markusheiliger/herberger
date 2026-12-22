using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Authorization;

namespace Herberger.Platform.Api.Authentication;

/// <summary>Requires an active member; optionally one with administrator access.</summary>
public sealed class ActiveMemberRequirement(bool requireAdministrator) : IAuthorizationRequirement
{
    public bool RequireAdministrator { get; } = requireAdministrator;
}

/// <summary>The reason a member check failed, used to choose 401 or 403 and the audit reason.</summary>
public sealed class DenialFailureReason(IAuthorizationHandler handler, DenialReason reason, string message)
    : AuthorizationFailureReason(handler, message)
{
    public DenialReason Reason { get; } = reason;
}

/// <summary>
/// Reloads the member on every request and rejects them when they are no longer active or their security stamp
/// changed, so revocation takes effect on the next request (FR-008, research R2).
/// </summary>
public sealed class MemberValidationHandler(PlatformDatabase database) : AuthorizationHandler<ActiveMemberRequirement>
{
    public const string CurrentMemberKey = "herberger.member";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ActiveMemberRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);
        var http = context.Resource as HttpContext;
        var memberId = context.User.GetSubjectId();
        if (memberId is null || context.User.GetCallerKind() != CallerKind.Member)
        {
            context.Fail(new DenialFailureReason(this, DenialReason.Unauthenticated, "Not a member."));
            return;
        }

        var member = http?.Items[CurrentMemberKey] as Member
            ?? await database.ReadAsync(
                s => GetMemberForAuthQuery.ById(memberId.Value).ExecuteAsync(s, http?.RequestAborted ?? default),
                http?.RequestAborted ?? default).ConfigureAwait(false);

        if (member is null || !AccessPolicy.MayUseClient(member.Status)
            || member.SecurityStamp != context.User.FindFirst(PlatformClaims.SecurityStamp)?.Value)
        {
            context.Fail(new DenialFailureReason(this, DenialReason.Revoked, "The member's access changed."));
            return;
        }

        if (requirement.RequireAdministrator && !AccessPolicy.MayAdminister(member.Status, member.IsAdministrator))
        {
            context.Fail(new DenialFailureReason(this, DenialReason.Forbidden, "Administrator access is required."));
            return;
        }

        if (http is not null)
        {
            http.Items[CurrentMemberKey] = member;
        }

        context.Succeed(requirement);
    }
}

public static class CurrentMemberExtensions
{
    /// <summary>The member loaded by <see cref="MemberValidationHandler"/> for this request.</summary>
    public static Member GetCurrentMember(this HttpContext context) =>
        context?.Items[MemberValidationHandler.CurrentMemberKey] as Member
        ?? throw new InvalidOperationException("The endpoint does not require a member.");
}
