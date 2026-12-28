using Herberger.Platform.Api.Problems;
using Microsoft.AspNetCore.Http.Features;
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
    public const string Staff = "/api/staff/v1";
    public const string StaffManager = Staff + "/manager";
    public const string StaffJob = Staff + "/job";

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

    /// <summary>Answers requests that match no endpoint: unknown versions get 400, everything else 404.</summary>
    public static IEndpointRouteBuilder MapApiFallbacks(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        foreach (var area in new[] { "management", "client", "staff" })
        {
            app.Map($"/api/{area}/{{version}}/{{**rest}}", (string version) => Unmatched(version))
                .ExcludeFromDescription();
            app.Map($"/api/{area}/{{version}}", (string version) => Unmatched(version))
                .ExcludeFromDescription();
        }

        app.Map("/api/{**rest}", () => NotFound()).ExcludeFromDescription();
        return app;
    }

    public static IResult Unmatched(string version) =>
        SupportedVersions.Contains(version, StringComparer.Ordinal)
            ? NotFound()
            : ProblemMapping.Problem(
                ProblemTypes.UnsupportedVersion,
                extensions: new Dictionary<string, object?> { ["supportedVersions"] = SupportedVersions });

    public static async Task RequireJsonContentType(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var accepts = context.GetEndpoint()?.Metadata.GetMetadata<IAcceptsMetadata>();
        if (accepts is not null && accepts.ContentTypes.Contains("application/json", StringComparer.OrdinalIgnoreCase)
            && (!accepts.IsOptional || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            && (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var type)
                || !string.Equals(type.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase)))
        {
            await ProblemMapping.Problem(ProblemTypes.UnsupportedMediaType).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static IResult NotFound() =>
        ProblemMapping.Problem(ProblemTypes.NotFound, "Nothing exists at this address. Check the address and the API version.");
}
