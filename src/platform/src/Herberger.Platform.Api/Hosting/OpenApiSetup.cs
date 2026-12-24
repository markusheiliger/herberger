using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing.Patterns;
using YamlDotNet.Serialization;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Generates one OpenAPI document per interface. The contract tests compare each with its committed,
/// contract-first file (research R4, FR-041).
/// </summary>
public static class OpenApiSetup
{
    private static readonly HashSet<string> _methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    public static IServiceCollection AddPlatformOpenApi(this IServiceCollection services) =>
        services.AddEndpointsApiExplorer();

    public static IEndpointRouteBuilder MapPlatformOpenApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        MapDocument(app, ApiRoutes.ManagementDocument, ApiRoutes.Management);
        MapDocument(app, ApiRoutes.ClientDocument, ApiRoutes.Client);
        MapDocument(app, ApiRoutes.StaffDocument, ApiRoutes.Staff);
        return app;
    }

    private static void MapDocument(IEndpointRouteBuilder app, string name, string prefix)
    {
        var document = new Lazy<JsonObject>(() =>
        {
            var resource = $"{name}.v1.openapi.yaml";
            using var stream = typeof(OpenApiSetup).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Missing embedded OpenAPI contract {resource}.");
            using var reader = new StreamReader(stream);
            var yaml = new DeserializerBuilder()
                .WithDuplicateKeyChecking()
                .WithAttemptingUnquotedStringTypeDeserialization()
                .Build();
            var contract = JsonSerializer.SerializeToNode(yaml.Deserialize<Dictionary<string, object?>>(reader))!.AsObject();
            var endpoints = app.ServiceProvider.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
                .ApiDescriptionGroups.Items.Where(group => group.GroupName == name)
                .SelectMany(group => group.Items);
            return GenerateDocument(contract, prefix, endpoints);
        });

        app.MapGet($"/openapi/{name}.json", () => Results.Json(document.Value)).ExcludeFromDescription();
    }

    internal static JsonObject GenerateDocument(JsonObject contract, string prefix, IEnumerable<ApiDescription> endpoints)
    {
        if (contract["servers"]?[0]?["url"]?.GetValue<string>() != prefix)
        {
            throw new InvalidOperationException($"The OpenAPI contract must use {prefix} as its server URL.");
        }

        // API Explorer owns the operation inventory. The contract supplies the descriptions, schemas and
        // error responses that cannot be inferred from endpoint handlers returning IResult.
        var declaredPaths = contract["paths"]!.AsObject();
        var paths = new JsonObject();
        foreach (var endpoint in endpoints)
        {
            var route = OpenApiPath(endpoint.RelativePath!);
            if (route != prefix && !route.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"OpenAPI route {route} is outside its server prefix {prefix}.");
            }

            var path = route == prefix ? "/" : route[prefix.Length..];
            var method = endpoint.HttpMethod!.ToLowerInvariant();
            var operationName = $"{endpoint.HttpMethod} {route}";
            if (declaredPaths[path] is not JsonObject declaredPath || declaredPath[method] is not JsonObject declaredOperation)
            {
                throw new InvalidOperationException($"OpenAPI has no contract for {operationName}.");
            }

            if (paths[path] is not JsonObject pathItem)
            {
                pathItem = CopyExcept(declaredPath, _methods.Contains);
                paths.Add(path, pathItem);
            }

            var declaredResponses = declaredOperation["responses"]!.AsObject();
            var responses = CopyExcept(declaredResponses, IsSuccessStatus);
            foreach (var status in endpoint.SupportedResponseTypes.Select(r => r.StatusCode).Where(r => r is >= 200 and < 300).Distinct())
            {
                var key = status.ToString(CultureInfo.InvariantCulture);
                if (!declaredResponses.TryGetPropertyValue(key, out var response))
                {
                    throw new InvalidOperationException($"OpenAPI does not document status {status} for {operationName}.");
                }

                responses.Add(key, response?.DeepClone());
            }

            var missingStatus = declaredResponses.Select(response => response.Key)
                .FirstOrDefault(status => IsSuccessStatus(status) && !responses.ContainsKey(status));
            if (missingStatus is not null)
            {
                throw new InvalidOperationException($"OpenAPI documents status {missingStatus} for {operationName}, but the endpoint does not produce it.");
            }

            var operation = CopyExcept(declaredOperation, key => key == "responses");
            operation.Add("responses", responses);
            pathItem.Add(method, operation);
        }

        foreach (var (path, item) in declaredPaths)
        {
            foreach (var method in item!.AsObject().Select(property => property.Key).Where(_methods.Contains))
            {
                if (paths[path]?[method] is null)
                {
                    throw new InvalidOperationException($"OpenAPI documents {method.ToUpperInvariant()} {prefix}{path}, but the endpoint is not mapped.");
                }
            }
        }

        var generated = CopyExcept(contract, key => key == "paths");
        generated.Add("paths", paths);
        return generated;
    }

    private static JsonObject CopyExcept(JsonObject source, Func<string, bool> exclude) =>
        new(source.Where(p => !exclude(p.Key)).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));

    private static bool IsSuccessStatus(string status) => status.Length == 3 && status[0] == '2';

    private static string OpenApiPath(string template) =>
        "/" + string.Join('/', RoutePatternFactory.Parse(template).PathSegments.Select(segment =>
            string.Concat(segment.Parts.Select(part => part switch
            {
                RoutePatternLiteralPart literal => literal.Content,
                RoutePatternParameterPart parameter => $"{{{parameter.Name}}}",
                RoutePatternSeparatorPart separator => separator.Content,
                _ => throw new InvalidOperationException($"Unsupported route pattern part in {template}."),
            }))));
}
