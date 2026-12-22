using Herberger.Platform.Api.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace Herberger.Platform.Api.Authorization;

/// <summary>
/// The authorization policies (data-model.md Authorization Rules). Each policy accepts exactly one credential
/// type, so a credential used on the wrong prefix gets 401. Resource checks in endpoints return 404 when revealing
/// existence would leak data and 403 otherwise (FR-003, FR-005).
/// </summary>
public static class Policies
{
    public const string Administrator = "Administrator";
    public const string Coach = "Coach";
    public const string StaffManager = "StaffManager";
    public const string JobCredential = "JobCredential";

    public static AuthorizationBuilder AddPlatformPolicies(this AuthorizationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .AddPolicy(Administrator, p => p
                .AddAuthenticationSchemes(PlatformClaims.ManagementScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveMemberRequirement(requireAdministrator: true)))
            .AddPolicy(Coach, p => p
                .AddAuthenticationSchemes(PlatformClaims.ClientScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveMemberRequirement(requireAdministrator: false)))
            .AddPolicy(StaffManager, p => p
                .AddAuthenticationSchemes(PlatformClaims.StaffManagerScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(PlatformClaims.CallerKindClaim, "manager"))
            .AddPolicy(JobCredential, p => p
                .AddAuthenticationSchemes(PlatformClaims.JobScheme)
                .RequireAuthenticatedUser()
                .RequireClaim(PlatformClaims.CallerKindClaim, "job"));
    }
}
