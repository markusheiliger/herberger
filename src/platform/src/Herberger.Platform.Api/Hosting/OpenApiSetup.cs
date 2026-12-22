using Herberger.Platform.Api.Routing;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Generates one OpenAPI document per interface. The contract tests compare each with its committed,
/// contract-first file (research R4, FR-041).
/// </summary>
public static class OpenApiSetup
{
    public static IServiceCollection AddPlatformOpenApi(this IServiceCollection services)
    {
        foreach (var document in new[] { ApiRoutes.ManagementDocument, ApiRoutes.ClientDocument, ApiRoutes.StaffDocument })
        {
            services.AddOpenApi(document, o => o.ShouldInclude = d => d.GroupName == document);
        }

        return services;
    }
}
