using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Claim_and_revocation_serialize_on_the_registration(bool claimFirst)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = await database.DataSource.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        Assert.NotNull(await new LockActiveManagerQuery(registration.Id)
            .ExecuteAsync(new DbSession(connection, transaction), cancellation));

        Task<ClaimResult> Claim() => coordinator.ClaimAsync(jobId, registration.Id, new byte[32], cancellation);
        Task<bool> Revoke() => coordinator.RevokeManagerAsync(registration.Id, club.Administrator.Id, cancellation);

        var claim = claimFirst ? Claim() : null;
        var revoke = claimFirst ? null : Revoke();
        Task first = (Task?)claim ?? revoke!;
        await AnalysisDriver.WaitForAsync(async () => first.IsCompleted ||
            await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND @pid = ANY(pg_blocking_pids(pid)))
                """, new { pid = connection.ProcessID }));
        Assert.False(first.IsCompleted, "The first operation must wait for the registration lock.");
        claim ??= Claim();
        revoke ??= Revoke();
        await transaction.CommitAsync(cancellation);

        Assert.True(await revoke);
        var result = await claim;
        Assert.Equal(claimFirst ? ClaimStatus.Claimed : ClaimStatus.ManagerInactive, result.Status);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory,
            "SELECT count(*) FROM app.job_attempt WHERE manager_id = @Id AND ended_at IS NULL", new { registration.Id }));
        Assert.Equal(claimFirst ? 1L : 0L, await Seed.QueryAsync<long>(factory,
            "SELECT count(*) FROM app.job_attempt WHERE manager_id = @Id AND result = 'failed'", new { registration.Id }));
    }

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
            Assert.Equal(HttpStatusCode.OK, (await done.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } })).StatusCode);
        }

        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        Assert.Equal(HttpStatusCode.OK, (await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registration.Id}/revoke")).StatusCode);

        var attempts = await Seed.QueryAsync<string[]>(
            factory,
            "SELECT array_agg(result || ':' || coalesce(failure_reason, '') ORDER BY job_id) FROM app.job_attempt WHERE manager_id = @Id AND job_id <> @finished",
            new { registration.Id, finished });
        Assert.All(attempts, a => Assert.Equal("failed:the Staff Manager was revoked", a));
        Assert.Equal(2, attempts.Length);
        factory.Time.Advance(ClaimExpiryService.Interval);
        foreach (var jobId in new[] { first, second })
        {
            await AnalysisDriver.WaitForAsync(async () =>
                await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }) == "available");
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
    public async Task Revocation_settlement_resumes_after_restart_and_drains_multiple_batches()
    {
        const int total = (2 * JobCoordinator.SettlementBatchSize) + 1;
        PlatformDependencies dependencies;
        Guid managerId;
        var cancellation = TestContext.Current.CancellationToken;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Jobs:RevocationSweepEnabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            var club = await StaffSeed.ClubAsync(before, [1]);
            var registration = await StaffSeed.ManagerAsync(before, club.Administrator.Id);
            managerId = registration.Id;
            var coordinator = before.Services.GetRequiredService<JobCoordinator>();
            using var manager = StaffSession.For(before, registration.Secret);
            string credential = string.Empty;
            for (var i = 0; i < total; i++)
            {
                var video = await MediaSeed.AcceptedVideoAsync(before, club.MatchId, club.Coach.Id, [1]);
                var (_, jobId) = await StaffSeed.JobAsync(before, video.Id, club.Coach.Id);
                if (i == 0)
                {
                    await Seed.ExecuteAsync(before, "UPDATE app.job SET attempt_count = 2 WHERE id = @jobId", new { jobId });
                }

                (_, credential) = await manager.ClaimAsync(jobId);
            }

            Assert.True(await coordinator.RevokeManagerAsync(managerId, club.Administrator.Id, cancellation));
            Assert.False(await coordinator.RevokeManagerAsync(managerId, club.Administrator.Id, cancellation));
            using var invalidated = StaffSession.For(before, credential);
            Assert.Equal(HttpStatusCode.Unauthorized, (await invalidated.GetAsync("/job")).StatusCode);
            Assert.Equal((long)total, await Seed.QueryAsync<long>(before,
                "SELECT count(*) FROM app.job_attempt WHERE manager_id = @managerId AND ended_at IS NOT NULL AND revocation_pending", new { managerId }));
            Assert.Equal((long)total, await CountJobsAsync(before, "claimed"));
            Assert.Equal(JobCoordinator.SettlementBatchSize, await coordinator.SettleRevokedAttemptsAsync(cancellation));
            Assert.Equal((long)total - JobCoordinator.SettlementBatchSize, await CountJobsAsync(before, "claimed"));
        }

        await using var after = new PlatformFactory(dependencies);
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", cancellation);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        await AnalysisDriver.WaitForAsync(async () => await CountJobsAsync(after, "claimed") == 0);
        Assert.Equal(total - 1L, await CountJobsAsync(after, "available"));
        Assert.Equal(1L, await CountJobsAsync(after, "failed"));
        Assert.Equal(0L, await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job_attempt WHERE revocation_pending"));
        Assert.Equal(0, await after.Services.GetRequiredService<JobCoordinator>().SettleRevokedAttemptsAsync(cancellation));
        Assert.Equal(1L, await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.email_delivery WHERE template = 'manager-revoked'"));
        Assert.Equal(1L, await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.email_delivery WHERE template = 'job-failed'"));
    }

    private static Task<long> CountJobsAsync(PlatformFactory factory, string state) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE state::text = @state", new { state });
}
