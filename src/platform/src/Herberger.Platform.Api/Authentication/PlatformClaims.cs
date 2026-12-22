using System.Security.Claims;
using Herberger.Platform.Domain.Authorization;

namespace Herberger.Platform.Api.Authentication;

/// <summary>Claims in Platform-issued cookies and tokens, and the authentication scheme names.</summary>
public static class PlatformClaims
{
    public const string Subject = "sub";
    public const string SecurityStamp = "stamp";
    public const string CallerKindClaim = "kind";

    public const string ManagementScheme = "Management";
    public const string ClientScheme = "Client";
    public const string StaffManagerScheme = "StaffManager";
    public const string JobScheme = "JobCredential";

    public static ClaimsPrincipal ForMember(Guid memberId, string securityStamp, string scheme) =>
        new(new ClaimsIdentity(
            [
                new Claim(Subject, memberId.ToString()),
                new Claim(SecurityStamp, securityStamp),
                new Claim(CallerKindClaim, "member"),
            ],
            scheme,
            Subject,
            null));

    public static Guid? GetSubjectId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal?.FindFirst(Subject)?.Value, out var id) ? id : null;

    public static CallerKind GetCallerKind(this ClaimsPrincipal principal) =>
        principal?.FindFirst(CallerKindClaim)?.Value switch
        {
            "member" => CallerKind.Member,
            "manager" => CallerKind.Manager,
            "job" => CallerKind.Job,
            _ => CallerKind.Anonymous,
        };
}
