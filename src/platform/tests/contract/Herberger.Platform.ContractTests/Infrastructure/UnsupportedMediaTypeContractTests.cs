using System.Net;
using System.Text;
using System.Text.Json;

namespace Herberger.Platform.ContractTests.Infrastructure;

[Collection(ContractDependenciesCollection.Name)]
public sealed class UnsupportedMediaTypeContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Client_preference_write_rejects_non_json_without_changing_the_preference()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        using var request = AsText(HttpMethod.Patch, $"{ClientSession.Prefix}/me/notification-settings",
            """{"notificationEmailsEnabled":false}""");
        await AssertRejectedAsync(client.Client, request, ResponseSchemaValidator.Client);

        using var profile = await client.GetAsync("/me");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.True((await ManagementSession.JsonAsync(profile)).GetProperty("notificationEmailsEnabled").GetBoolean());
    }

    [Fact]
    public async Task Management_roster_rejects_non_json_without_changing_assignments_or_version()
    {
        await using var factory = await CreateAsync();
        using var admin = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Administrator", true));
        using var created = await admin.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var teamId = (await ManagementSession.JsonAsync(created)).GetProperty("id").GetGuid();
        var path = $"/teams/{teamId}";
        var coach = await Seed.MemberAsync(factory, "Coach", false);
        using var request = AsText(HttpMethod.Put, ManagementSession.Prefix + path + "/coaches",
            JsonSerializer.Serialize(new { memberIds = new[] { coach.Id } }));
        Assert.NotNull(created.Headers.ETag);
        request.Headers.IfMatch.Add(created.Headers.ETag);
        await AssertRejectedAsync(admin.Client, request, ResponseSchemaValidator.Management);

        using var unchanged = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        Assert.Equal(created.Headers.ETag, unchanged.Headers.ETag);
        using var roster = await admin.GetAsync(path + "/coaches");
        Assert.Equal(HttpStatusCode.OK, roster.StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(roster)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Staff_progress_and_outcome_reject_non_json_without_advancing_the_attempt()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        using var progress = AsText(HttpMethod.Post, $"{StaffSession.Prefix}/job/progress", """{"percent":50}""");
        using var outcome = AsText(HttpMethod.Post, $"{StaffSession.Prefix}/job/outcome", """{"result":"failed"}""");
        await AssertRejectedAsync(job.Client, progress, ResponseSchemaValidator.Staff);
        await AssertRejectedAsync(job.Client, outcome, ResponseSchemaValidator.Staff);
        Assert.True(await Seed.QueryAsync<bool>(factory, """
            SELECT progress_percent IS NULL AND last_progress_at IS NULL AND ended_at IS NULL AND outcome_payload IS NULL
            FROM app.job_attempt WHERE id = @attemptId
            """, new { attemptId }));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static HttpRequestMessage AsText(HttpMethod method, string path, string body) =>
        new(method, path) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    private static async Task AssertRejectedAsync(HttpClient client, HttpRequestMessage request, ResponseSchemaValidator contract)
    {
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        await contract.AssertMatchesAsync(response);
        var body = await ManagementSession.JsonAsync(response);
        Assert.Equal(415, body.GetProperty("status").GetInt32());
        Assert.Equal("https://herberger.app/problems/unsupported-media-type", body.GetProperty("type").GetString());
        Assert.Contains("Content-Type: application/json", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }
}
