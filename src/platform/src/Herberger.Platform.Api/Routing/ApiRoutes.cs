using Herberger.Platform.Api.Problems;
using Microsoft.AspNetCore.Http.Metadata;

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
        MapApiGroup(app, Management, ManagementDocument);

    public static RouteGroupBuilder MapClientApi(this IEndpointRouteBuilder app) =>
        MapApiGroup(app, Client, ClientDocument);

    public static RouteGroupBuilder MapStaffManagerApi(this IEndpointRouteBuilder app) =>
        MapApiGroup(app, StaffManager, StaffDocument);

    public static RouteGroupBuilder MapStaffJobApi(this IEndpointRouteBuilder app) =>
        MapApiGroup(app, StaffJob, StaffDocument);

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
        SupportedVersions.Contains(version, StringComparer.OrdinalIgnoreCase)
            ? NotFound()
            : ProblemMapping.Problem(
                ProblemTypes.UnsupportedVersion,
                $"Version '{version}' is not supported. Update the application to use a supported version.",
                new Dictionary<string, object?> { ["supportedVersions"] = SupportedVersions });

    private static IResult NotFound() =>
        ProblemMapping.Problem(ProblemTypes.NotFound, "Nothing exists at this address. Check the address and the API version.");

    private static RouteGroupBuilder MapApiGroup(IEndpointRouteBuilder app, string prefix, string document)
    {
        var group = app.MapGroup(prefix).WithGroupName(document);
        ((IEndpointConventionBuilder)group).Finally(static endpoint =>
        {
            // Validate JSON after routing and authorization so the API fallback cannot turn a 415 into a 404.
            if (endpoint.Metadata.OfType<IAcceptsMetadata>().LastOrDefault() is { ContentTypes: ["application/json"] } body)
            {
                endpoint.Metadata.Add(new HandlerValidatedJsonBody(body));
            }
        });
        return group;
    }
}

internal sealed record HandlerValidatedJsonBody(IAcceptsMetadata Declaration) : IAcceptsMetadata
{
    public IReadOnlyList<string> ContentTypes => [];
    public Type? RequestType => Declaration.RequestType;
    public bool IsOptional => Declaration.IsOptional;
}
