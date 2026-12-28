using System.Text.Json.Nodes;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>
/// The OpenAPI document the Platform generates for each interface must match its committed, contract-first
/// file (FR-041). Live response bodies are also checked against the committed schemas by
/// <see cref="ResponseSchemaValidator"/>.
/// </summary>
public sealed class OpenApiDriftTests(ContractTestFactory factory) : IClassFixture<ContractTestFactory>
{
    public static TheoryData<string, string> Documents => new()
    {
        { "client", nameof(RepositoryPaths.ClientDocument) },
        { "staff", nameof(RepositoryPaths.StaffDocument) },
        { "management", nameof(RepositoryPaths.ManagementDocument) },
    };

    [Fact]
    public async Task Management_declares_the_required_antiforgery_header_only_on_protected_mutations()
    {
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/management.json", TestContext.Current.CancellationToken))!;
        var component = document["components"]!["parameters"]!["AntiforgeryToken"]!;
        Assert.Equal("X-XSRF-TOKEN", (string?)component["name"]);
        Assert.Equal("header", (string?)component["in"]);
        Assert.True((bool?)component["required"]);
        Assert.Equal("string", (string?)component["schema"]?["type"]);

        var operations = document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject())
            .Where(entry => entry.Key is "get" or "head" or "post" or "put" or "patch" or "delete")
            .Where(entry => (entry.Value?["parameters"]?.AsArray() ?? [])
                .Any(parameter => (string?)parameter?["$ref"] == "#/components/parameters/AntiforgeryToken"))
            .Select(entry => (string?)entry.Value?["operationId"])
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            ["archiveTeam", "createTeam", "deleteArtifact", "deleteVideo", "inviteMember", "registerStaffManager", "reinviteMember",
                "renameTeam", "retryEmailDelivery", "revokeMember", "revokeStaffManager", "setTeamCoaches", "updateMember", "updateNotificationSettings"],
            operations);
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public async Task Generated_document_matches_committed_contract(string documentName, string committedPathProperty)
    {
        var committedPath = (string)typeof(RepositoryPaths).GetProperty(committedPathProperty)!.GetValue(null)!;
        var committed = YamlJson.Load(committedPath);
        var prefix = committed["servers"]![0]!["url"]!.GetValue<string>().TrimEnd('/');

        using var client = factory.CreateClient();
        var generatedJson = await client.GetStringAsync($"/openapi/{documentName}.json", TestContext.Current.CancellationToken);
        var generated = JsonNode.Parse(generatedJson)!;

        var expected = Operations(committed, string.Empty);
        var actual = Operations(generated, prefix);

        var missing = expected.Except(actual).Order().ToArray();
        var undocumented = actual.Except(expected).Order().ToArray();
        Assert.True(
            missing.Length == 0 && undocumented.Length == 0,
            $"""
            The {documentName} API drifted from {Path.GetFileName(committedPath)}.
            Documented but not implemented: {string.Join(", ", missing)}
            Implemented but not documented: {string.Join(", ", undocumented)}
            """);

        // The committed document factors the API prefix into its server URL.
        var generatedPaths = Assert.IsType<JsonObject>(generated["paths"]);
        generated["paths"] = new JsonObject(generatedPaths.Select(path =>
            KeyValuePair.Create(RelativePath(path.Key, prefix), path.Value?.DeepClone())));

        var committedObject = Assert.IsType<JsonObject>(committed);
        var generatedObject = Assert.IsType<JsonObject>(generated);
        var differentSections = committedObject.Select(entry => entry.Key)
            .Union(generatedObject.Select(entry => entry.Key), StringComparer.Ordinal)
            .Where(key => !committedObject.ContainsKey(key) || !generatedObject.ContainsKey(key)
                || !JsonNode.DeepEquals(committedObject[key], generatedObject[key]))
            .Order(StringComparer.Ordinal);
        Assert.True(
            JsonNode.DeepEquals(committed, generated),
            $"The generated {documentName} OpenAPI document differs from {Path.GetFileName(committedPath)} in: {string.Join(", ", differentSections)}.");

        AssertReadinessResponses(generated);
    }

    private static void AssertReadinessResponses(JsonNode document)
    {
        foreach (var (path, item) in document["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (method is not ("get" or "head" or "post" or "put" or "patch" or "delete" or "options" or "trace"))
                {
                    continue;
                }

                var response = ResolveComponent(document, "responses", operation?["responses"]?["503"]);
                var description = (string?)response?["description"];
                var retryAfter = ResolveComponent(document, "headers", response?["headers"]?["Retry-After"]);
                var context = $"{method.ToUpperInvariant()} {path} 503";
                Assert.True(description?.Contains("not-ready", StringComparison.Ordinal) == true, $"{context} must describe the readiness gate.");
                Assert.True((string?)retryAfter?["schema"]?["type"] == "integer", $"{context} must declare Retry-After in seconds.");
                if (method == "head")
                {
                    Assert.True(response?["content"] is null, $"{context} must not declare a body.");
                }
                else
                {
                    var schema = response?["content"]?["application/problem+json"]?["schema"];
                    Assert.True(schema is not null, $"{context} must declare a problem document.");
                }
            }
        }
    }

    private static JsonNode? ResolveComponent(JsonNode document, string section, JsonNode? declaration) =>
        (string?)declaration?["$ref"] is { } reference
            ? document["components"]?[section]?[reference.Split('/')[^1]]
            : declaration;

    /// <summary>"METHOD /path STATUS" for every 2xx response, with the server prefix removed.</summary>
    private static HashSet<string> Operations(JsonNode document, string prefixToStrip)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, item) in document["paths"] as JsonObject ?? [])
        {
            var relative = RelativePath(path, prefixToStrip);
            foreach (var (method, operation) in item as JsonObject ?? [])
            {
                if (method is "parameters" or "summary" or "description" or "servers")
                {
                    continue;
                }

                foreach (var (status, _) in operation?["responses"] as JsonObject ?? [])
                {
                    if (status.StartsWith('2'))
                    {
                        result.Add($"{method.ToUpperInvariant()} {relative} {status}");
                    }
                }
            }
        }

        return result;
    }

    private static string RelativePath(string path, string prefix) =>
        prefix.Length > 0 && path.StartsWith(prefix + "/", StringComparison.Ordinal) ? path[prefix.Length..] : path;
}
