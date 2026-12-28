using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// Revoking a Staff Manager ends every open attempt as failed, invalidates its job credentials and queues one
/// revocation email to the registered contact address with no club data (User Story 5 scenario 2, FR-038a).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class ManagerRevocationTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Revocation_ends_open_attempts_invalidates_credentials_and_emails_the_contact()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [4]);
        var finishedVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [5]);
        var (_, first) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (_, second) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var (_, finished) = await StaffSeed.JobAsync(factory, finishedVideo.Id, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, "Garage rig");
        var bystander = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, "Other rig");
        using var manager = StaffSession.For(factory, registration.Secret);
        using var otherManager = StaffSession.For(factory, bystander.Secret);
        var (_, credentialA) = await manager.ClaimAsync(first);
        var (_, credentialB) = await manager.ClaimAsync(second);
        var (_, credentialDone) = await manager.ClaimAsync(finished);
        using (var done = StaffSession.For(factory, credentialDone))
        {
            var uploadId = await done.UploadArtifactAsync("detection-results", [1]);
            Assert.Equal(HttpStatusCode.OK, (await done.SendAsync(
                HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } })).StatusCode);
        }

        await Seed.ExecuteAsync(factory,
            """
            UPDATE app.member SET notification_emails_enabled = false;
            CREATE FUNCTION app.block_revocation_settlement() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'test settlement outage' USING ERRCODE = '40001';
            END $$;
            CREATE TRIGGER block_revocation_settlement BEFORE UPDATE ON app.job_attempt
            FOR EACH ROW WHEN (NEW.failure_reason = 'the Staff Manager was revoked')
            EXECUTE FUNCTION app.block_revocation_settlement();
            """);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var revoked = await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registration.Id}/revoke");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal("pending", (await ManagementSession.JsonAsync(revoked)).GetProperty("settlementStatus").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/manager/me")).StatusCode);
        foreach (var credential in new[] { credentialA, credentialB, credentialDone })
        {
            using var job = StaffSession.For(factory, credential);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.GetAsync("/job")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" })).StatusCode);
        }

        await WaitForStatusAsync("retrying");
        Assert.Equal(2L, await Seed.QueryAsync<long>(
            factory, "SELECT count(*) FROM app.job_attempt WHERE manager_id = @Id AND ended_at IS NULL", new { registration.Id }));
        await Seed.ExecuteAsync(factory, "DROP TRIGGER block_revocation_settlement ON app.job_attempt");
        await WaitForStatusAsync("completed");

        var attempts = await Seed.QueryAsync<string[]>(
            factory,
            "SELECT array_agg(result || ':' || coalesce(failure_reason, '') ORDER BY job_id) FROM app.job_attempt WHERE manager_id = @Id AND job_id <> @finished",
            new { registration.Id, finished });
        Assert.All(attempts, a => Assert.Equal("failed:the Staff Manager was revoked", a));
        Assert.Equal(2, attempts.Length);
        foreach (var jobId in new[] { first, second })
        {
            Assert.Equal("available", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
            Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT attempt_count FROM app.job WHERE id = @jobId", new { jobId }));
        }

        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @finished", new { finished }));
        Assert.Equal(HttpStatusCode.OK, (await otherManager.GetAsync("/manager/me")).StatusCode);

        var email = await Seed.QueryAsync<(string Recipient, string Model)>(
            factory, "SELECT recipient::text, model::text FROM app.email_delivery WHERE template = 'manager-revoked'");
        Assert.Equal(registration.ContactEmail, email.Recipient, ignoreCase: true);
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery"));
        Assert.Equal("queued", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.email_delivery"));
        var model = JsonDocument.Parse(email.Model).RootElement;
        Assert.Equal(["managerName"], model.EnumerateObject().Select(p => p.Name));
        foreach (var clubData in new[] { "Under 12", "Derby day", "Carl", "Ada", club.VideoId.ToString(), first.ToString() })
        {
            Assert.DoesNotContain(clubData, email.Model, StringComparison.OrdinalIgnoreCase);
        }

        Task WaitForStatusAsync(string expected) => AnalysisDriver.WaitForAsync(async () =>
        {
            factory.Time.Advance(TimeSpan.FromSeconds(30));
            var found = await administrator.GetAsync($"/staff-managers/{registration.Id}");
            Assert.Equal(HttpStatusCode.OK, found.StatusCode);
            return (await ManagementSession.JsonAsync(found)).GetProperty("settlementStatus").GetString() == expected;
        });
    }
}
