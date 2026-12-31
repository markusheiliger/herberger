using System.Net.Mime;
using Herberger.Platform.Api.Routing;
using Microsoft.OpenApi;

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

    // Describe the raw stream without using Accepts, which matches Content-Type before authorization.
    internal static RouteHandlerBuilder WithBinaryRequestBody(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    [MediaTypeNames.Application.Octet] = new()
                    {
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" },
                    },
                },
            };
            return Task.CompletedTask;
        });
}
