using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>
/// Validates real responses against a committed OpenAPI document: the operation and status code must be
/// documented, and a JSON body must match the documented schema (FR-041).
/// </summary>
public sealed class ResponseSchemaValidator
{
    private readonly JsonNode _document;
    private readonly string _serverPrefix;
    private readonly List<(Regex Pattern, string Template)> _paths;

    private ResponseSchemaValidator(JsonNode document)
    {
        _document = document;
        _serverPrefix = document["servers"]?[0]?["url"]?.GetValue<string>().TrimEnd('/') ?? string.Empty;
        _paths = (document["paths"] as JsonObject ?? [])
            .Select(p => (new Regex("^" + Regex.Replace(Regex.Escape(p.Key), @"\\\{[^}]+}", "[^/]+") + "$"), p.Key))
            .ToList();
    }

    public static ResponseSchemaValidator Client { get; } = Load(RepositoryPaths.ClientDocument);

    public static ResponseSchemaValidator Staff { get; } = Load(RepositoryPaths.StaffDocument);

    public static ResponseSchemaValidator Management { get; } = Load(RepositoryPaths.ManagementDocument);

    public static ResponseSchemaValidator Load(string path) => new(YamlJson.Load(path));

    /// <summary>Validates a response that has already been read; returns the list of problems (empty when valid).</summary>
    public IReadOnlyList<string> Check(HttpMethod method, string requestPath, int status, string? contentType, string body)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(requestPath);
        var path = requestPath.Split('?')[0];
        if (!path.StartsWith(_serverPrefix, StringComparison.Ordinal))
        {
            return [$"{path} is outside the document's server prefix {_serverPrefix}."];
        }

        path = path[_serverPrefix.Length..];
        var template = _paths.FirstOrDefault(p => p.Pattern.IsMatch(path)).Template;
        if (template is null)
        {
            return [$"{method} {path} is not documented."];
        }

        var operation = _document["paths"]![template]![method.Method.ToLowerInvariant()];
        if (operation is null)
        {
            return [$"{method} {template} is not documented."];
        }

        var responses = operation["responses"]!;
        var response = Resolve(responses[status.ToString(System.Globalization.CultureInfo.InvariantCulture)] ?? responses["default"]);
        if (response is null)
        {
            return [$"{method} {template} does not _document status {status}."];
        }

        if (method == HttpMethod.Head)
        {
            return body.Length == 0 ? [] : [$"{method} {template} {status} must not return a body."];
        }

        var media = (contentType ?? string.Empty).Split(';')[0].Trim();
        var content = response["content"] as JsonObject;
        if (content is null || content.Count == 0)
        {
            return string.IsNullOrEmpty(body) || media.Length == 0 ? [] : [$"{method} {template} {status} documents no body."];
        }

        var matched = content.ContainsKey(media) ? media : content.ContainsKey(media.Split('/')[0] + "/*") ? media.Split('/')[0] + "/*" : "*/*";
        var schemaNode = content[matched]?["schema"];
        if (schemaNode is null)
        {
            return [$"{method} {template} {status} does not _document content type '{media}'."];
        }

        // A byte range of a JSON representation need not itself be a JSON document.
        if (!matched.EndsWith("json", StringComparison.Ordinal) || status == 206)
        {
            return [];
        }

        var schema = JsonSchema.FromText(Inline(schemaNode, 0).ToJsonString(), baseUri: new Uri($"https://herberger.test/{Guid.NewGuid():N}"));
        using var json = JsonDocument.Parse(body);
        var result = schema.Evaluate(json.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? []
            : (result.Details ?? [])
                .Where(d => d.Errors is not null)
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))
                .DefaultIfEmpty("The body does not match the schema.")
                .ToArray();
    }

    /// <summary>Reads the response and fails the test with every mismatch.</summary>
    public async Task AssertMatchesAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = await response.Content.ReadAsStringAsync();
        var errors = Check(
            response.RequestMessage!.Method,
            response.RequestMessage.RequestUri!.AbsolutePath,
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.ToString(),
            body);
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Prepend("The response does not match the contract:")));
    }

    private JsonNode? Resolve(JsonNode? node)
    {
        var reference = node?["$ref"]?.GetValue<string>();
        return reference is null ? node : Resolve(Pointer(reference));
    }

    private JsonNode Pointer(string reference)
    {
        JsonNode? current = _document;
        foreach (var segment in reference.TrimStart('#', '/').Split('/'))
        {
            current = current?[segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
        }

        return current ?? throw new InvalidDataException($"Unresolved reference {reference}.");
    }

    private JsonNode Inline(JsonNode node, int depth)
    {
        if (depth > 32)
        {
            throw new InvalidDataException("Schema references are nested too deeply.");
        }

        switch (node)
        {
            case JsonObject obj when obj["$ref"] is JsonValue reference:
                return Inline(Pointer(reference.GetValue<string>()), depth + 1);
            case JsonObject obj:
                return new JsonObject(obj.Select(kv => KeyValuePair.Create(kv.Key, kv.Value is null ? null : Inline(kv.Value, depth + 1))));
            case JsonArray array:
                return new JsonArray(array.Select(item => item is null ? null : Inline(item, depth + 1)).ToArray());
            default:
                return node.DeepClone();
        }
    }
}
