namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Checks the validator itself against the shared components of the committed documents.</summary>
public sealed class ResponseSchemaValidatorTests
{
    [Fact]
    public void Committed_documents_load_and_share_the_problem_schema()
    {
        foreach (var path in new[] { RepositoryPaths.ClientDocument, RepositoryPaths.StaffDocument, RepositoryPaths.ManagementDocument })
        {
            var document = YamlJson.Load(path);
            Assert.Equal("3.1.0", document["openapi"]!.GetValue<string>());
            Assert.NotNull(document["components"]!["schemas"]!["Problem"]);
            Assert.NotNull(document["components"]!["schemas"]!["PageInfo"]);
        }
    }

    [Fact]
    public void Undocumented_operation_is_reported()
    {
        var errors = ResponseSchemaValidator.Client.Check(HttpMethod.Get, "/api/client/v1/not-documented", 200, "application/json", "{}");

        Assert.Contains(errors, e => e.Contains("not documented", StringComparison.Ordinal));
    }

    [Fact]
    public void Head_checks_status_and_body_without_requiring_problem_content()
    {
        var contract = ResponseSchemaValidator.Client;
        const string path = "/api/client/v1/videos/00000000-0000-0000-0000-000000000000/playback";

        Assert.Empty(contract.Check(HttpMethod.Head, path, 404, "application/problem+json", ""));
        Assert.NotEmpty(contract.Check(HttpMethod.Head, path, 404, "application/problem+json", "{}"));
        Assert.NotEmpty(contract.Check(HttpMethod.Head, path, 201, null, ""));
    }
}
