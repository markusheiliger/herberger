using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Herberger.Platform.Api.Hosting;

internal sealed class OpenApiContract(string name, JsonObject document)
{
    public JsonObject Document { get; } = document;

    public static OpenApiContract Load(string name)
    {
        var resource = $"openapi/{name}.v1.openapi.yaml";
        using var stream = typeof(OpenApiContract).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded contract {resource}.");
        using var reader = new StreamReader(stream);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return new OpenApiContract(name, Convert(yaml.Documents.Single().RootNode)!.AsObject());
    }

    public InvalidDataException Drift(string detail) => new($"The {name} OpenAPI contract drifted: {detail}.");

    public JsonNode? Resolve(JsonNode? node) => ResolveReference(Document, node);

    public void CheckJsonShape(JsonNode expected, Type type, JsonSerializerOptions options, string context)
    {
        var actual = options.GetJsonSchemaAsNode(type);
        CheckShape([expected], actual, actual, context);
    }

    private void CheckShape(IEnumerable<JsonNode> expected, JsonNode actual, JsonNode actualRoot, string context)
    {
        var parts = expected.SelectMany(SchemaParts).ToArray();
        actual = ResolveReference(actualRoot, actual)!;

        // The serializer exposes wire shape, not validation in handlers (e.g. enum values and ranges).
        // Nullable request DTO members can support reporting validation errors for missing required fields.
        var expectedTypes = parts.SelectMany(Types).ToHashSet(StringComparer.Ordinal);
        var actualTypes = Types(actual).ToHashSet(StringComparer.Ordinal);
        if (actual["pattern"] is not null && (actualTypes.Contains("integer") || actualTypes.Contains("number")))
        {
            // Web JSON options also accept quoted numbers on input.
            actualTypes.Remove("string");
        }

        if (expectedTypes.Count != 0 && !expectedTypes.SetEquals(actualTypes))
        {
            throw Drift($"{context} documents {string.Join("/", expectedTypes)} but serializes as {string.Join("/", actualTypes)}");
        }

        foreach (var part in parts)
        {
            if ((string?)part["format"] is "uuid" or "date-time" && !JsonNode.DeepEquals(part["format"], actual["format"]))
            {
                throw Drift($"{context} has a different JSON format");
            }
        }

        var properties = parts.SelectMany(part => part["properties"] as JsonObject ?? []).ToLookup(property => property.Key);
        var actualProperties = actual["properties"] as JsonObject ?? [];
        if (!properties.Select(property => property.Key).ToHashSet(StringComparer.Ordinal)
                .SetEquals(actualProperties.Select(property => property.Key)))
        {
            throw Drift($"{context} has different JSON properties");
        }

        foreach (var property in properties)
        {
            CheckShape(property.Select(value => value.Value!), actualProperties[property.Key]!, actualRoot, $"{context}.{property.Key}");
        }

        var items = parts.Select(part => part["items"]).OfType<JsonNode>().ToArray();
        if (items.Length > 0)
        {
            CheckShape(items, actual["items"] ?? throw Drift($"{context} has no item schema"), actualRoot, $"{context}[]");
        }
    }

    private IEnumerable<JsonNode> SchemaParts(JsonNode schema)
    {
        var resolved = Resolve(schema)!;
        return resolved["allOf"] is JsonArray parts
            ? parts.OfType<JsonNode>().SelectMany(SchemaParts).Prepend(resolved)
            : [resolved];
    }

    private static IEnumerable<string> Types(JsonNode schema) => schema["type"] switch
    {
        JsonArray array => array.Select(node => node!.GetValue<string>()).Where(type => type != "null"),
        JsonValue value => [value.GetValue<string>()],
        _ => [],
    };

    private static JsonNode? ResolveReference(JsonNode document, JsonNode? node)
    {
        if (node is not JsonObject obj || obj["$ref"] is not JsonValue reference)
        {
            return node;
        }

        var pointer = reference.GetValue<string>();
        if (pointer == "#")
        {
            return document;
        }

        if (!pointer.StartsWith("#/", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unsupported OpenAPI reference {pointer}.");
        }

        var current = document;
        foreach (var segment in pointer[2..].Split('/'))
        {
            current = current[segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)]
                ?? throw new InvalidDataException($"Unresolved OpenAPI reference {pointer}.");
        }

        return current;
    }

    private static JsonNode? Convert(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(
            entry => KeyValuePair.Create(((YamlScalarNode)entry.Key).Value!, Convert(entry.Value)))),
        YamlSequenceNode sequence => new JsonArray(sequence.Children.Select(Convert).ToArray()),
        YamlScalarNode scalar => ConvertScalar(scalar),
        _ => throw new InvalidDataException($"Unsupported OpenAPI YAML node {node.NodeType}."),
    };

    private static JsonValue? ConvertScalar(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        if (scalar.Style != ScalarStyle.Plain)
        {
            return JsonValue.Create(value);
        }

        return value switch
        {
            "" or "null" or "~" => null,
            "true" => JsonValue.Create(true),
            "false" => JsonValue.Create(false),
            _ when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) => JsonValue.Create(integer),
            _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number),
            _ => JsonValue.Create(value),
        };
    }
}
