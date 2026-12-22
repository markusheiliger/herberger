using System.Text.Json.Nodes;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>
/// The OpenAPI document the Platform generates for each interface must match its committed, contract-first
/// file (FR-041). The comparison covers every operation (path and method) and its success status codes;
/// response bodies are checked against the committed schemas by <see cref="ResponseSchemaValidator"/>.
/// </summary>
public sealed class OpenApiDriftTests(ContractTestFactory factory) : IClassFixture<ContractTestFactory>
{
    public static TheoryData<string, string> Documents => new()
    {
        { "client", nameof(RepositoryPaths.ClientDocument) },
        { "staff", nameof(RepositoryPaths.StaffDocument) },
        { "management", nameof(RepositoryPaths.ManagementDocument) },
    };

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
