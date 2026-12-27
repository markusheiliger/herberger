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

        var result = await AuthorizationFailureAsync(context, reason, recorder).ConfigureAwait(false);
        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    internal static async Task<IResult> AuthorizationFailureAsync(HttpContext context, DenialReason reason, AccessDenialRecorder recorder)
    {
        await recorder.RecordAsync(context, reason).ConfigureAwait(false);
        if (reason == DenialReason.Forbidden)
        {
            return await ForbiddenAsync(context).ConfigureAwait(false);
        }

        var path = context.Request.Path;
        if (path.StartsWithSegments(ApiRoutes.StaffJob, StringComparison.OrdinalIgnoreCase))
        {
            return Denials.JobAuthenticationProblem();
        }

        var detail = path.StartsWithSegments(ApiRoutes.StaffManager, StringComparison.OrdinalIgnoreCase)
            ? "The Platform could not authenticate the Staff Manager. Check the configured Staff Manager credential or ask a club administrator for help."
            : "Sign in again to continue.";
        return ProblemMapping.Problem(ProblemTypes.Unauthenticated, detail);
    }

    /// <summary>
    /// A member without administrator access learns whom to ask (User Story 2, scenario 4): the detail names an
    /// active administrator, and the <c>contact</c> extension carries the same name for the Web UI.
    /// </summary>
    private static async Task<IResult> ForbiddenAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IEndpointGroupNameMetadata>()?.EndpointGroupName != ApiRoutes.ManagementDocument)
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

/// <summary>Denials from checks inside endpoints, with access-denial auditing.</summary>
public static class Denials
{
    public static IResult InactiveJobClaim() => new InactiveJobClaimResult();

    internal static IResult JobAuthenticationProblem() => ProblemMapping.Problem(ProblemTypes.Unauthenticated,
        "The Platform could not authorize this job request. Stop this attempt and let the Staff Manager obtain a new claim.");

    public static IResult OutOfScope() => new OutOfScopeResult();

    public static async Task<IResult> UnauthenticatedAsync(HttpContext context, string detail)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.RequestServices.GetRequiredService<AccessDenialRecorder>().RecordAsync(context, DenialReason.Unauthenticated).ConfigureAwait(false);
        return ProblemMapping.Problem(ProblemTypes.Unauthenticated, detail);
    }

    public static async Task<IResult> NotFoundAsync(HttpContext context,
        string detail = "It doesn't exist, or you don't have access to it. Check the address, or ask one of the club's administrators for access.")
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.RequestServices.GetRequiredService<AccessDenialRecorder>().RecordAsync(context, DenialReason.OutOfScope).ConfigureAwait(false);
        return ProblemMapping.Problem(ProblemTypes.NotFound, detail);
    }

    public static async Task<IResult> ForbiddenAsync(HttpContext context, string detail)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.RequestServices.GetRequiredService<AccessDenialRecorder>().RecordAsync(context, DenialReason.Forbidden).ConfigureAwait(false);
        return ProblemMapping.Problem(ProblemTypes.Forbidden, detail);
    }

    // Execute after the mutation's transaction has finished, including when an upload mutation is refused.
    private sealed class OutOfScopeResult : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var result = await NotFoundAsync(httpContext).ConfigureAwait(false);
            await result.ExecuteAsync(httpContext).ConfigureAwait(false);
        }
    }

    private sealed class InactiveJobClaimResult : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            await httpContext.RequestServices.GetRequiredService<AccessDenialRecorder>()
                .RecordAsync(httpContext, DenialReason.Unauthenticated).ConfigureAwait(false);
            await JobAuthenticationProblem().ExecuteAsync(httpContext).ConfigureAwait(false);
        }
    }
}
