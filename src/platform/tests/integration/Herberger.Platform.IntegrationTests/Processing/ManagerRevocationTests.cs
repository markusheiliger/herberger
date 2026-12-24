using System.Net;
using System.Text.Json;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Templates;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.DependencyInjection;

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
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false");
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
            var uploadId = await done.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.OK, (await done.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "succeeded", artifactUploadIds = new[] { uploadId } })).StatusCode);
        }

        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        Assert.Equal(HttpStatusCode.OK, (await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registration.Id}/revoke")).StatusCode);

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
        foreach (var credential in new[] { credentialA, credentialB })
        {
            using var job = StaffSession.For(factory, credential);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.GetAsync("/job")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/manager/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherManager.GetAsync("/manager/me")).StatusCode);
        var claimAfterAuthentication = await factory.Services.GetRequiredService<JobCoordinator>()
            .ClaimAsync(first, registration.Id, StaffCredentials.NewJobCredential().Hash, TestContext.Current.CancellationToken);
        Assert.Equal(ClaimStatus.ManagerInactive, claimAfterAuthentication.Status);
        using var previouslyFinished = StaffSession.For(factory, credentialDone);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previouslyFinished.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);

        var email = await Seed.QueryAsync<(string Recipient, string Model)>(
            factory, "SELECT recipient::text, model::text FROM app.email_delivery WHERE template = 'manager-revoked'");
        Assert.Equal(registration.ContactEmail, email.Recipient, ignoreCase: true);
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery"));
        var model = JsonDocument.Parse(email.Model).RootElement;
        Assert.Equal(["managerName"], model.EnumerateObject().Select(p => p.Name));
        foreach (var clubData in new[] { "Under 12", "Derby day", "Carl", "Ada", club.VideoId.ToString(), first.ToString() })
        {
            Assert.DoesNotContain(clubData, email.Model, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Revocation_email_does_not_render_club_details()
    {
        var email = new TemplateRenderer().Render(
            EmailTemplate.ManagerRevoked,
            new Dictionary<string, string?>
            {
                ["managerName"] = "Garage rig",
                ["clubName"] = "Private Club Name",
                ["publicBaseUrl"] = "https://private.example.org",
            });

        foreach (var body in new[] { email.HtmlBody, email.TextBody })
        {
            Assert.Contains("Garage rig", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Private Club Name", body, StringComparison.Ordinal);
            Assert.DoesNotContain("private.example.org", body, StringComparison.Ordinal);
        }
    }
}
