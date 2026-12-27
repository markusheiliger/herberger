using System.Globalization;
using System.Text.Json.Nodes;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Combines the live endpoint descriptions with the published, contract-first OpenAPI metadata (FR-041).
/// </summary>
internal static class OpenApiSetup
{
    private static readonly Dictionary<string, string> _prefixes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [ApiRoutes.ManagementDocument] = ApiRoutes.Management,
            [ApiRoutes.ClientDocument] = ApiRoutes.Client,
            [ApiRoutes.StaffDocument] = ApiRoutes.Staff,
        };

    public static void MapPlatformOpenApi(this IEndpointRouteBuilder app) =>
        app.MapGet("/openapi/{documentName}.json", GenerateAsync).ExcludeFromDescription();

    // Upload handlers read HttpRequest.Body directly, so only the documentation needs this metadata.
    public static RouteHandlerBuilder WithBinaryRequestBody(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new RawRequestBody("application/octet-stream"));

    private static async Task<IResult> GenerateAsync(
        string documentName, IApiDescriptionGroupCollectionProvider explorer,
        IAuthorizationPolicyProvider policies, IOptions<JsonOptions> jsonOptions)
    {
        if (!_prefixes.TryGetValue(documentName, out var prefix))
        {
            return Results.NotFound();
        }

        var contract = OpenApiContract.Load(documentName.ToLowerInvariant());
        if ((string?)contract.Document["servers"]?[0]?["url"] != prefix)
        {
            throw contract.Drift($"expected the server URL {prefix}");
        }

        var documentedPaths = contract.Document["paths"]!.AsObject();
        var paths = new JsonObject();
        foreach (var api in explorer.ApiDescriptionGroups.Items
                     .Where(group => string.Equals(group.GroupName, documentName, StringComparison.OrdinalIgnoreCase))
                     .SelectMany(group => group.Items))
        {
            var route = RoutePatternFactory.Parse(api.RelativePath!);
            var fullPath = "/" + string.Join('/', route.PathSegments.Select(segment =>
                string.Concat(segment.Parts.Select(part => part switch
                {
                    RoutePatternParameterPart parameter => "{" + parameter.Name + "}",
                    RoutePatternLiteralPart literal => literal.Content,
                    RoutePatternSeparatorPart separator => separator.Content,
                    _ => throw contract.Drift($"unsupported route pattern {api.RelativePath}"),
                }))));
            var method = api.HttpMethod!.ToLowerInvariant();
            if (!fullPath.StartsWith(prefix + "/", StringComparison.Ordinal)
                || documentedPaths[fullPath[prefix.Length..]] is not JsonObject item
                || item[method] is not JsonObject operation)
            {
                throw contract.Drift($"undocumented endpoint {api.HttpMethod} {fullPath}");
            }

            var context = $"{api.HttpMethod} {fullPath}";
            await CheckSecurityAsync(contract, operation, api, policies, context).ConfigureAwait(false);
            CheckAntiforgery(contract, item, operation, api, context);
            CheckParameters(contract, item, operation, api, jsonOptions.Value, context);
            CheckBodies(contract, operation, api, jsonOptions.Value, context);

            var path = fullPath[prefix.Length..];
            if (paths[path] is not JsonObject generatedItem)
            {
                generatedItem = new JsonObject(item.Where(entry => entry.Key is "parameters" or "description" or "summary" or "servers")
                    .Select(entry => KeyValuePair.Create(entry.Key, entry.Value?.DeepClone())));
                paths.Add(path, generatedItem);
            }

            if (!generatedItem.TryAdd(method, operation.DeepClone()))
            {
                throw contract.Drift($"multiple endpoints for {context}");
            }
        }

        var missing = documentedPaths.SelectMany(path => path.Value!.AsObject()
            .Where(entry => entry.Key is "get" or "put" or "post" or "delete" or "options" or "head" or "patch" or "trace")
            .Where(entry => paths[path.Key]?[entry.Key] is null)
            .Select(entry => $"{entry.Key.ToUpperInvariant()} {prefix}{path.Key}")).ToArray();
        if (missing.Length > 0)
        {
            throw contract.Drift($"missing endpoints: {string.Join(", ", missing)}");
        }

        contract.Document["paths"] = paths;
        return Results.Json(contract.Document);
    }

    private static async Task CheckSecurityAsync(
        OpenApiContract contract, JsonObject operation, ApiDescription api, IAuthorizationPolicyProvider policies, string context)
    {
        var metadata = api.ActionDescriptor.EndpointMetadata;
        var policy = metadata.OfType<IAllowAnonymous>().Any()
            ? null
            : await AuthorizationPolicy.CombineAsync(policies, metadata.OfType<IAuthorizeData>(), metadata.OfType<AuthorizationPolicy>())
                .ConfigureAwait(false);
        var schemes = policy?.AuthenticationSchemes.Select(scheme => scheme switch
        {
            PlatformClaims.ClientScheme => "memberBearer",
            PlatformClaims.ManagementScheme => "managementCookie",
            PlatformClaims.StaffManagerScheme => "managerSecret",
            PlatformClaims.JobScheme => "jobCredential",
            _ => throw contract.Drift($"{context} uses unknown authentication scheme {scheme}"),
        }).ToArray() ?? [];
        var security = (operation["security"] ?? contract.Document["security"])!.AsArray();
        if (policy is not null && schemes.Length != 1
            || security.Count != schemes.Length
            || security.Zip(schemes).Any(pair => pair.First is not JsonObject { Count: 1 } requirement
                || requirement[pair.Second] is not JsonArray { Count: 0 }))
        {
            throw contract.Drift($"{context} has different authentication requirements");
        }
    }

    private static void CheckAntiforgery(OpenApiContract contract, JsonObject item, JsonObject operation, ApiDescription api, string context)
    {
        var requirement = api.ActionDescriptor.EndpointMetadata.OfType<ManagementCookieSetup.AntiforgeryHeaderMetadata>().SingleOrDefault();
        var header = requirement?.Name ?? ManagementCookieSetup.AntiforgeryHeader;
        var declared = (item["parameters"]?.AsArray() ?? []).Concat(operation["parameters"]?.AsArray() ?? [])
            .Select(contract.Resolve)
            .Where(parameter => string.Equals((string?)parameter?["name"], header, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var required = requirement is not null && !ManagementCookieSetup.IssuesToken(api.HttpMethod!);
        if (declared.Length != (required ? 1 : 0) ||
            (required && ((string?)declared[0]?["in"] != "header" || (bool?)declared[0]?["required"] != true ||
                (string?)contract.Resolve(declared[0]?["schema"])?["type"] != "string")))
        {
            throw contract.Drift($"{context} has a different {header} requirement");
        }
    }

    private static void CheckParameters(
        OpenApiContract contract, JsonObject path, JsonObject operation, ApiDescription api, JsonOptions json, string context)
    {
        // Headers consumed by middleware or handlers are not part of ApiExplorer's parameter binding metadata.
        var documented = (path["parameters"]?.AsArray() ?? []).Concat(operation["parameters"]?.AsArray() ?? [])
            .Select(parameter => contract.Resolve(parameter)!)
            .Where(parameter => (string?)parameter["in"] is "path" or "query")
            .ToDictionary(parameter => $"{parameter["in"]}:{parameter["name"]}", StringComparer.OrdinalIgnoreCase);
        var implemented = api.ParameterDescriptions.Where(parameter => parameter.Source == BindingSource.Path || parameter.Source == BindingSource.Query)
            .ToDictionary(parameter => $"{(parameter.Source == BindingSource.Path ? "path" : "query")}:{parameter.Name}", StringComparer.OrdinalIgnoreCase);
        if (!documented.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(implemented.Keys))
        {
            throw contract.Drift($"{context} has different path or query parameters");
        }

        foreach (var (key, parameter) in implemented)
        {
            var declaration = documented[key];
            if (parameter.IsRequired != ((bool?)declaration["required"] ?? false))
            {
                throw contract.Drift($"{context} has different binding requirements for {key}");
            }

            contract.CheckJsonShape(declaration["schema"]!, parameter.Type, json.SerializerOptions, $"{context} {key}");
        }
    }

    private static void CheckBodies(OpenApiContract contract, JsonObject operation, ApiDescription api, JsonOptions json, string context)
    {
        var body = contract.Resolve(operation["requestBody"]);
        var requestContent = body?["content"]?.AsObject() ?? [];
        var implementedRequestContent = api.SupportedRequestFormats.Select(format => format.MediaType)
            .Concat(api.ActionDescriptor.EndpointMetadata.OfType<HandlerValidatedJsonBody>().SelectMany(body => body.Declaration.ContentTypes))
            .Concat(api.ActionDescriptor.EndpointMetadata.OfType<RawRequestBody>().Select(body => body.ContentType));
        if (!requestContent.Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(implementedRequestContent))
        {
            throw contract.Drift($"{context} has different request content types");
        }

        var request = api.ParameterDescriptions.SingleOrDefault(parameter => parameter.Source == BindingSource.Body);
        if (request is not null && requestContent["application/json"]?["schema"] is JsonNode requestSchema)
        {
            if (request.IsRequired != ((bool?)body?["required"] ?? false))
            {
                throw contract.Drift($"{context} has different request body requirements");
            }

            contract.CheckJsonShape(requestSchema, request.Type, json.SerializerOptions, $"{context} request");
        }

        var responses = operation["responses"]!.AsObject();
        var statuses = api.SupportedResponseTypes.Where(response => response.StatusCode is >= 200 and < 300)
            .ToDictionary(response => response.StatusCode);
        if (!responses.Select(response => response.Key).Where(status => status.StartsWith('2')).ToHashSet(StringComparer.Ordinal)
                .SetEquals(statuses.Keys.Select(status => status.ToString(CultureInfo.InvariantCulture))))
        {
            throw contract.Drift($"{context} has different success responses");
        }

        foreach (var (status, response) in statuses)
        {
            var content = contract.Resolve(responses[status.ToString(CultureInfo.InvariantCulture)])?["content"]?.AsObject() ?? [];
            string[] implementedContent = string.Equals(api.HttpMethod, HttpMethods.Head, StringComparison.OrdinalIgnoreCase)
                ? []
                : [.. response.ApiResponseFormats.Select(format => format.MediaType)
                    .Concat(api.ActionDescriptor.EndpointMetadata.OfType<IProducesResponseTypeMetadata>()
                        .Where(metadata => metadata.StatusCode == status).SelectMany(metadata => metadata.ContentTypes))];
            // Forwarded job inputs carry the stored media type, not a fixed response type.
            var forwardsStoredType = content.Count == 1 && content.ContainsKey("*/*") && implementedContent is ["application/octet-stream"];
            if (!forwardsStoredType && !content.Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(implementedContent))
            {
                throw contract.Drift($"{context} response {status} has different content types");
            }

            if (response.Type is not null && response.Type != typeof(void) && content["application/json"]?["schema"] is JsonNode schema)
            {
                contract.CheckJsonShape(schema, response.Type, json.SerializerOptions, $"{context} response {status}");
            }
        }
    }

    private sealed record RawRequestBody(string ContentType);
}
