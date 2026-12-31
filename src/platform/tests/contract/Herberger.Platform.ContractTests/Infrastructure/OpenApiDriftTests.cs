using System.Text.Json.Nodes;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>
/// The OpenAPI document the Platform generates for each interface must match its committed, contract-first
/// file (FR-041). Compare the wire metadata the runtime generates: paths, methods, request media types and
/// success statuses. Prose and schemas that aren't inferred from endpoints are verified on real responses.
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

                var operationKey = $"{method.ToUpperInvariant()} {relative}";
                result.Add(operationKey);
                foreach (var (media, _) in operation?["requestBody"]?["content"] as JsonObject ?? [])
                {
                    result.Add($"{operationKey} accepts {media}");
                }

                foreach (var (status, _) in operation?["responses"] as JsonObject ?? [])
                {
                    if (status.StartsWith('2'))
                    {
                        result.Add($"{operationKey} returns {status}");
                    }
                }
            }
        }

        return result;
    }
}
