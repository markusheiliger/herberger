using System.Net;
using System.Text;

namespace Herberger.Platform.ContractTests.Infrastructure;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ValidationContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const string InvalidInput = "private-binding-input";

    [Fact]
    public async Task Client_reports_safe_errors_for_malformed_bodies_and_invalid_paging()
    {
        await using var factory = await CreateAsync();
        using var client = await ClientSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Coach", false));
        using var body = MalformedJson(HttpMethod.Patch, $"{ClientSession.Prefix}/me/notification-settings");
        using var query = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/teams?limit={InvalidInput}");
        using var explicitField = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/teams?limit=-1");

        await AssertInvalidAsync(client.Client, body, ResponseSchemaValidator.Client, "body");
        await AssertInvalidAsync(client.Client, query, ResponseSchemaValidator.Client, "parameters");
        await AssertInvalidAsync(client.Client, explicitField, ResponseSchemaValidator.Client, "limit");
    }

    [Fact]
    public async Task Management_reports_safe_errors_for_malformed_bodies_and_invalid_typed_queries()
    {
        await using var factory = await CreateAsync();
        using var admin = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Administrator", true));
        var prefix = ManagementSession.Prefix;
        var id = Guid.NewGuid();
        using var team = MalformedJson(HttpMethod.Post, $"{prefix}/teams");
        using var recovery = MalformedJson(HttpMethod.Post, $"{prefix}/auth/recovery");
        using var members = new HttpRequestMessage(HttpMethod.Get, $"{prefix}/members?eligibleForCoaching={InvalidInput}");
        using var retry = new HttpRequestMessage(HttpMethod.Post, $"{prefix}/email-deliveries/{id}/retry?operationId={InvalidInput}");
        using var video = new HttpRequestMessage(HttpMethod.Delete, $"{prefix}/videos/{id}?operationId={InvalidInput}");
        using var artifact = new HttpRequestMessage(HttpMethod.Delete, $"{prefix}/artifacts/{id}?operationId={InvalidInput}");

        await AssertInvalidAsync(admin.Client, team, ResponseSchemaValidator.Management, "body");
        await AssertInvalidAsync(admin.Client, recovery, ResponseSchemaValidator.Management, "body");
        await AssertInvalidAsync(admin.Client, members, ResponseSchemaValidator.Management, "parameters");
        await AssertInvalidAsync(admin.Client, retry, ResponseSchemaValidator.Management, "parameters");
        await AssertInvalidAsync(admin.Client, video, ResponseSchemaValidator.Management, "parameters");
        await AssertInvalidAsync(admin.Client, artifact, ResponseSchemaValidator.Management, "parameters");
    }

    [Fact]
    public async Task Staff_reports_safe_errors_for_malformed_progress_and_invalid_resource_filters()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        using var body = MalformedJson(HttpMethod.Post, $"{StaffSession.Prefix}/job/progress");
        using var query = new HttpRequestMessage(HttpMethod.Get, $"{StaffSession.Prefix}/manager/jobs/available?maxCpuCores={InvalidInput}");

        await AssertInvalidAsync(job.Client, body, ResponseSchemaValidator.Staff, "body");
        await AssertInvalidAsync(manager.Client, query, ResponseSchemaValidator.Staff, "parameters");
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static HttpRequestMessage MalformedJson(HttpMethod method, string path) =>
        new(method, path) { Content = new StringContent("{\"" + InvalidInput + "\":", Encoding.UTF8, "application/json") };

    private static async Task AssertInvalidAsync(HttpClient client, HttpRequestMessage request, ResponseSchemaValidator contract, string field)
    {
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await contract.AssertMatchesAsync(response);
        Assert.DoesNotContain(InvalidInput, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var body = await ManagementSession.JsonAsync(response);
        Assert.Equal("https://herberger.app/problems/validation-failed", body.GetProperty("type").GetString());
        var error = Assert.Single(body.GetProperty("errors").EnumerateObject());
        Assert.Equal(field, error.Name);
        Assert.All(error.Value.EnumerateArray(), message => Assert.False(string.IsNullOrWhiteSpace(message.GetString())));
    }
}
