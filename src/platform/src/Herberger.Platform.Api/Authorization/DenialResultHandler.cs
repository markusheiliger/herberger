using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Herberger.Platform.Api.Authorization;

/// <summary>
/// Turns failed authorization into problem documents and audit entries: missing, invalid or revoked credentials
/// get 401; a known member without the required access gets 403 (contracts/http-conventions.md).
/// </summary>
public sealed class DenialResultHandler(AccessDenialRecorder recorder) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _fallback = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Succeeded)
        {
            await _fallback.HandleAsync(next, context, policy, authorizeResult).ConfigureAwait(false);
            return;
        }

        var reason = authorizeResult.AuthorizationFailure?.FailureReasons.OfType<DenialFailureReason>().FirstOrDefault()?.Reason
            ?? (authorizeResult.Challenged ? DenialReason.Unauthenticated : DenialReason.Forbidden);
        if (reason == DenialReason.Forbidden && context.User.GetCallerKind() == CallerKind.Anonymous)
        {
            reason = DenialReason.Unauthenticated;
        }

        await recorder.RecordAsync(context, reason).ConfigureAwait(false);
        var result = reason == DenialReason.Forbidden
            ? await ForbiddenAsync(context).ConfigureAwait(false)
            : ProblemMapping.Problem(ProblemTypes.Unauthenticated, CredentialGuidance(context.Request.Path));
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    private static string CredentialGuidance(PathString path)
    {
        if (path.StartsWithSegments(ApiRoutes.StaffJob, StringComparison.Ordinal))
        {
            return "The job credential is missing or no longer valid. Use the credential from an active claim; ask the Staff Manager for a new claim if this attempt ended.";
        }

        if (path.StartsWithSegments(ApiRoutes.StaffManager, StringComparison.Ordinal))
        {
            return "The Staff Manager secret is missing or not accepted. Check the configured secret or ask a club administrator for a new registration.";
        }

        if (path.StartsWithSegments(ApiRoutes.Client, StringComparison.Ordinal))
        {
            return "The Client access token is missing or not accepted. Refresh the session or sign in again.";
        }

        return "Your Management session is missing or no longer valid. Sign in again to continue.";
    }

    /// <summary>
    /// A member without administrator access learns whom to ask (User Story 2, scenario 4): the detail names an
    /// active administrator, and the <c>contact</c> extension carries the same name for the Web UI.
    /// </summary>
    private static async Task<IResult> ForbiddenAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(ApiRoutes.Management, StringComparison.Ordinal))
        {
            return ProblemMapping.Problem(ProblemTypes.Forbidden, "Your account doesn't have access to this. Ask one of the club's administrators.");
        }

        var contact = await context.RequestServices.GetRequiredService<PlatformDatabase>()
            .ReadAsync(s => GetAdministratorContactQuery.ExecuteAsync(s, context.RequestAborted), context.RequestAborted)
            .ConfigureAwait(false);
        return contact is null
            ? ProblemMapping.Problem(ProblemTypes.Forbidden, "Your account doesn't have administrator access. Ask one of the club's administrators if you need it.")
            : ProblemMapping.Problem(
                ProblemTypes.Forbidden,
                $"Your account doesn't have administrator access. Ask {contact}, one of the club's administrators, if you need it.",
                new Dictionary<string, object?> { ["contact"] = contact });
    }
}

/// <summary>Resource checks inside endpoints: deny with 404 when existence is sensitive, and record the denial.</summary>
public static class Denials
{
    public static Task<IResult> NotFoundAsync(
        HttpContext context,
        string detail = "It doesn't exist, or you don't have access to it. Check the address, or ask one of the club's administrators for access.") =>
        RecordAsync(context, DenialReason.OutOfScope, ProblemTypes.NotFound, detail);

    public static Task<IResult> ForbiddenAsync(HttpContext context, string detail) =>
        RecordAsync(context, DenialReason.Forbidden, ProblemTypes.Forbidden, detail);

    public static Task<IResult> UnauthenticatedAsync(HttpContext context, string detail, DenialReason reason = DenialReason.Unauthenticated) =>
        RecordAsync(context, reason, ProblemTypes.Unauthenticated, detail);

    private static async Task<IResult> RecordAsync(HttpContext context, DenialReason reason, ProblemType type, string detail)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.RequestServices.GetRequiredService<AccessDenialRecorder>().RecordAsync(context, reason).ConfigureAwait(false);
        return ProblemMapping.Problem(type, detail);
    }
}
