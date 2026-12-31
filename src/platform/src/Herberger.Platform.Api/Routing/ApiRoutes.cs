using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Hosting;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Net.Http.Headers;

namespace Herberger.Platform.Api.Routing;

/// <summary>
/// The versioned route groups (contracts/http-conventions.md). A request for an unknown major version returns
/// <c>400 unsupported-version</c> listing the supported versions (FR-007).
/// </summary>
public static class ApiRoutes
{
    public const string Management = "/api/management/v1";
    public const string Client = "/api/client/v1";
    public const string StaffManager = "/api/staff/v1/manager";
    public const string StaffJob = "/api/staff/v1/job";

    public const string ManagementDocument = "management";
    public const string ClientDocument = "client";
    public const string StaffDocument = "staff";

    public static readonly IReadOnlyList<string> SupportedVersions = ["v1"];

    public static RouteGroupBuilder MapManagementApi(this IEndpointRouteBuilder app) =>
        app.MapGroup(Management).WithGroupName(ManagementDocument);

    public static RouteGroupBuilder MapClientApi(this IEndpointRouteBuilder app) =>
        app.MapGroup(Client).WithGroupName(ClientDocument);

    public static RouteGroupBuilder MapStaffManagerApi(this IEndpointRouteBuilder app) =>
        app.MapGroup(StaffManager).WithGroupName(StaffDocument);

    public static RouteGroupBuilder MapStaffJobApi(this IEndpointRouteBuilder app) =>
        app.MapGroup(StaffJob).WithGroupName(StaffDocument);

    public static async Task CheckCredentialPrefixAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var path = context.Request.Path;
        var expected = path.StartsWithSegments(Management) ? PlatformClaims.ManagementScheme
            : path.StartsWithSegments(Client) ? PlatformClaims.ClientScheme
            : path.StartsWithSegments(StaffManager) ? PlatformClaims.StaffManagerScheme
            : path.StartsWithSegments(StaffJob) ? PlatformClaims.JobScheme
            : null;
        var authorization = context.Request.Headers.Authorization.ToString();
        var bearerScheme = authorization.StartsWith("Bearer hm_", StringComparison.OrdinalIgnoreCase) ? PlatformClaims.StaffManagerScheme
            : authorization.StartsWith("Bearer hj_", StringComparison.OrdinalIgnoreCase) ? PlatformClaims.JobScheme
            : authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? PlatformClaims.ClientScheme
            : null;
        if (expected is not null && (bearerScheme is not null && bearerScheme != expected
            || context.Request.Cookies.ContainsKey(ManagementCookieSetup.CookieName) && expected != PlatformClaims.ManagementScheme))
        {
            await context.RequestServices.GetRequiredService<AccessDenialRecorder>()
                .RecordAsync(context, DenialReason.Unauthenticated).ConfigureAwait(false);
            await ProblemMapping.Problem(ProblemTypes.Unauthenticated,
                "This credential isn't accepted on this interface. Sign in with the credential for this interface.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    public static Task RequireJsonContentTypeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var accepts = context.GetEndpoint()?.Metadata.GetMetadata<IAcceptsMetadata>();
        if (accepts?.ContentTypes.Contains("application/json", StringComparer.OrdinalIgnoreCase) == true
            && (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
                || !contentType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)))
        {
            return ProblemMapping.Problem(ProblemTypes.UnsupportedMediaType).ExecuteAsync(context);
        }

        return next(context);
    }

    /// <summary>Answers requests that match no endpoint: unknown versions get 400, everything else 404.</summary>
    public static Task HandleUnmatchedApiAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!context.Request.Path.StartsWithSegments("/api", out var rest)
            || context.GetEndpoint() is { } endpoint && endpoint.Metadata.GetMetadata<ManagementUiHosting.Fallback>() is null)
        {
            return next(context);
        }

        foreach (var area in new[] { "/management", "/client", "/staff" })
        {
            if (rest.StartsWithSegments(area, out var versionPath) && versionPath.Value is { Length: > 1 } path)
            {
                var separator = path.IndexOf('/', 1);
                var version = separator < 0 ? path[1..] : path[1..separator];
                if (version.Length > 0)
                {
                    return Unmatched(version).ExecuteAsync(context);
                }
            }
        }

        return NotFound().ExecuteAsync(context);
    }

    public static IResult Unmatched(string version) =>
        SupportedVersions.Contains(version, StringComparer.Ordinal)
            ? NotFound()
            : ProblemMapping.Problem(
                ProblemTypes.UnsupportedVersion,
                $"Version '{version}' is not supported. Update the application to use a supported version.",
                new Dictionary<string, object?> { ["supportedVersions"] = SupportedVersions });

    private static IResult NotFound() =>
        ProblemMapping.Problem(ProblemTypes.NotFound, "Nothing exists at this address. Check the address and the API version.");
}
