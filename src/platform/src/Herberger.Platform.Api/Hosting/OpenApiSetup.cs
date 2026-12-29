using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Generates one OpenAPI document per interface. The contract tests compare each with its committed,
/// contract-first file (research R4, FR-041).
/// </summary>
public static class OpenApiSetup
{
    private const string Conventions = " All rules in contracts/http-conventions.md apply. Within v1, changes only add things; consumers must tolerate unknown fields and enum values.";

    public static IServiceCollection AddPlatformOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        AddDocument(services, ApiRoutes.ManagementDocument, ApiRoutes.Management, "Management", ManagementApiContract.Document,
            "The Management Web UI's interface for club administration. It is Platform-internal and not shared with other components (research R4), but documented contract-first like the shared APIs.",
            "The Platform's own Management API, used only by the Management Web UI it serves.",
            new Credential(PlatformClaims.ManagementScheme, "managementCookie",
                "The administrator's session cookie. Unsafe methods also need the X-XSRF-TOKEN header.", ManagementCookieSetup.CookieName));
        AddDocument(services, ApiRoutes.ClientDocument, ApiRoutes.Client, "Client", ClientApiContract.Document,
            "The desktop Client's interface to a club's Platform: teams, matches, video, analyses and artifacts. Owned by the Platform (FR-006).",
            "The club stamp's Client API (HTTPS only).",
            new Credential(PlatformClaims.ClientScheme, "memberBearer", "A one-hour access token from POST /auth/token or POST /auth/refresh."));
        AddDocument(services, ApiRoutes.StaffDocument, ApiRoutes.Staff, "Staff", StaffApiContract.Document,
            "Trusted contributors run Staff Manager programs to discover and claim jobs. Before a claim, discovery exposes only the job ID, kind, resource needs and next attempt number. Staff Containers (Detector and Render) use the Staff SDK and a job credential to access only their claimed job's inputs and report progress, artifacts and outcome. Staff cannot browse members, teams or unrelated club data. The Platform coordinates jobs; it never runs detection or rendering itself (FR-032).",
            "The club stamp's Staff API (HTTPS only).",
            new Credential(PlatformClaims.StaffManagerScheme, "managerSecret", "A Staff Manager secret (`hm_\u2026`), valid only under /manager."),
            new Credential(PlatformClaims.JobScheme, "jobCredential", "A job credential (`hj_\u2026`) for one job attempt, valid only under /job."));

        return services;
    }

    private static void AddDocument(
        IServiceCollection services, string name, string prefix, string title, DocumentContract contract, string description,
        string serverDescription, params Credential[] credentials) =>
        services.AddOpenApi(name, options =>
        {
            options.ShouldInclude = endpoint => endpoint.GroupName == name;
            options.CreateSchemaReferenceId = type =>
                OpenApiOptions.CreateDefaultSchemaReferenceId(type) is null ? null : OpenApiContractTransformer.SchemaName(type.Type);
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = $"Herberger Platform {title} API";
                document.Info.Version = "1.0.0";
                document.Info.Description = description + Conventions;
                document.Servers = [new OpenApiServer { Url = prefix, Description = serverDescription }];
                var paths = new OpenApiPaths();
                foreach (var (path, operations) in document.Paths)
                {
                    if (!path.StartsWith(prefix + "/", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException($"The API route {path} is outside the {prefix} document.");
                    }

                    paths.Add(path[prefix.Length..], operations);
                }

                document.Paths = paths;
                var usedTags = paths.Values.SelectMany(path => path.Operations?.Values.AsEnumerable() ?? [])
                    .SelectMany(operation => operation.Tags?.AsEnumerable() ?? [])
                    .Select(tag => tag.Name)
                    .ToHashSet(StringComparer.Ordinal);
                document.Tags = document.Tags?.Where(tag => usedTags.Contains(tag.Name)).ToHashSet();
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
                foreach (var credential in credentials)
                {
                    document.Components.SecuritySchemes.Add(credential.Id, new OpenApiSecurityScheme
                    {
                        Type = credential.CookieName is null ? SecuritySchemeType.Http : SecuritySchemeType.ApiKey,
                        Scheme = credential.CookieName is null ? "bearer" : null,
                        In = credential.CookieName is null ? null : ParameterLocation.Cookie,
                        Name = credential.CookieName,
                        Description = credential.Description,
                    });
                }

                document.Security = Requirements(document, credentials);
                return Task.CompletedTask;
            });
            options.AddDocumentTransformer((document, context, cancellationToken) =>
                OpenApiContractTransformer.ApplyAsync(document, contract, context, cancellationToken));
            options.AddOperationTransformer(async (operation, context, _) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                if (!metadata.OfType<ITagsMetadata>().Any())
                {
                    operation.Tags = null;
                }

                if (!metadata.OfType<IAllowAnonymous>().Any())
                {
                    var provider = context.ApplicationServices.GetRequiredService<IAuthorizationPolicyProvider>();
                    var policy = await AuthorizationPolicy.CombineAsync(
                        provider, metadata.OfType<IAuthorizeData>(), metadata.OfType<AuthorizationPolicy>()).ConfigureAwait(false);
                    if (policy is not null)
                    {
                        var applicable = policy.AuthenticationSchemes
                            .Select(scheme => credentials.Single(credential => credential.Scheme == scheme))
                            .ToArray();
                        if (applicable.Length == 0)
                        {
                            throw new InvalidOperationException($"The API operation {context.Description.RelativePath} has no authentication scheme.");
                        }

                        if (applicable.Length < credentials.Length)
                        {
                            var document = context.Document
                                ?? throw new InvalidOperationException($"The API operation {context.Description.RelativePath} has no document.");
                            operation.Security = Requirements(document, applicable);
                        }

                        return;
                    }
                }

                operation.Security = [];
            });
        });

    private static List<OpenApiSecurityRequirement> Requirements(OpenApiDocument document, IEnumerable<Credential> credentials) =>
        credentials.Select(credential => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(credential.Id, document)] = [],
        }).ToList();

    private sealed record Credential(string Scheme, string Id, string Description, string? CookieName = null);
}
