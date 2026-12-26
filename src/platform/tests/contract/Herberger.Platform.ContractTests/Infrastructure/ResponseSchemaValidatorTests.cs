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

    [Theory]
    [InlineData("/api/client/v1/teams")]
    [InlineData("/api/staff/v1/manager/jobs/available")]
    [InlineData("/api/management/v1/teams")]
    public void Validation_errors_are_required_and_nonempty_only_for_validation_failed(string path)
    {
        var contract = path.Split('/')[2] switch
        {
            "client" => ResponseSchemaValidator.Client,
            "staff" => ResponseSchemaValidator.Staff,
            _ => ResponseSchemaValidator.Management,
        };
        IReadOnlyList<string> Check(string body) => contract.Check(HttpMethod.Get, path, 400, "application/problem+json", body);

        Assert.NotEmpty(Check("""{"type":"https://herberger.app/problems/validation-failed","title":"Invalid","status":400}"""));
        Assert.NotEmpty(Check("""{"type":"https://herberger.app/problems/validation-failed","title":"Invalid","status":400,"errors":{}}"""));
        Assert.Empty(Check("""{"type":"https://herberger.app/problems/unsupported-version","title":"Unsupported","status":400,"supportedVersions":["v1"]}"""));
    }
}
