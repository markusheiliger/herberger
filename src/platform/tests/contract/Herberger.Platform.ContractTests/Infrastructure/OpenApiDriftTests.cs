using System.Text.Json.Nodes;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>
/// The OpenAPI document the Platform generates for each interface must match its committed, contract-first
/// file (FR-041). Real response bodies are also checked by <see cref="ResponseSchemaValidator"/>.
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
    public async Task Staff_overview_distinguishes_discovery_metadata_from_claimed_job_inputs()
    {
        using var client = factory.CreateClient();
        var json = await client.GetStringAsync("/openapi/staff.json", TestContext.Current.CancellationToken);
        var description = JsonNode.Parse(json)!["info"]!["description"]!.GetValue<string>();

        Assert.Contains("Before a claim, discovery exposes only the job ID, kind, resource needs and next attempt number.",
            description, StringComparison.Ordinal);
        Assert.Contains("Staff Containers (Detector and Render) use the Staff SDK and a job credential to access only their claimed job's inputs",
            description, StringComparison.Ordinal);
        Assert.Contains("Staff cannot browse members, teams or unrelated club data.", description, StringComparison.Ordinal);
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
        var generated = JsonNode.Parse(generatedJson)!.AsObject();

        var expected = Operations(committed, string.Empty);
        var actual = Operations(generated, prefix);

        // ASP.NET uses absolute route patterns; the committed paths are relative to the versioned server.
        var paths = generated["paths"]!.AsObject();
        foreach (var (path, operation) in paths.ToArray())
        {
            if (path.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                paths.Remove(path);
                paths.Add(path[prefix.Length..], operation);
            }
        }

        var missing = expected.Except(actual).Order().ToArray();
        var undocumented = actual.Except(expected).Order().ToArray();
        var differingSections = committed.AsObject().Select(property => property.Key)
            .Union(generated.Select(property => property.Key), StringComparer.Ordinal)
            .Where(key => !JsonNode.DeepEquals(committed[key], generated[key]))
            .Order()
            .ToArray();
        Assert.True(
            JsonNode.DeepEquals(committed, generated),
            $"""
            The {documentName} API drifted from {Path.GetFileName(committedPath)}.
            Differing document sections: {string.Join(", ", differingSections)}
            Documented but not implemented: {string.Join(", ", missing)}
            Implemented but not documented: {string.Join(", ", undocumented)}
            """);
    }

    /// <summary>"METHOD /path STATUS" for every 2xx response, with the server prefix removed.</summary>
    private static HashSet<string> Operations(JsonNode document, string prefixToStrip)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, item) in document["paths"] as JsonObject ?? [])
        {
            var relative = prefixToStrip.Length > 0 && path.StartsWith(prefixToStrip, StringComparison.Ordinal)
                ? path[prefixToStrip.Length..]
                : path;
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
}
