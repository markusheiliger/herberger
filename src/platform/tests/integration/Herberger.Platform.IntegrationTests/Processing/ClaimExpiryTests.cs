using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// Claims expire after 5 minutes without progress, progress renews them, and the third failed or expired attempt
/// fails the job and queues one email per active administrator who has notification emails on (FR-030, FR-038a,
/// FR-038b).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class ClaimExpiryTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Claim_without_progress_for_5_minutes_expires_and_the_job_is_available_again()
    {
        await using var factory = await CreateAsync();
        var (jobId, manager) = await JobAndManagerAsync(factory);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);

        factory.Time.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        Assert.Equal(0, await ExpireAsync(factory));
        factory.Time.Advance(TimeSpan.FromSeconds(1));

        // The 30-second sweep runs on the platform's clock without being called.
        await WaitForAsync(async () => await StateAsync(factory, jobId) == "available");
        Assert.Equal("expired", await Seed.QueryAsync<string>(factory, "SELECT result FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
        using var expired = StaffSession.For(factory, credential);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/job")).StatusCode);
        var item = Assert.Single((await ManagementSession.JsonAsync(await manager.GetAsync("/manager/jobs/available"))).GetProperty("items").EnumerateArray());
        Assert.Equal(2, item.GetProperty("attemptNumber").GetInt32());
    }

    [Fact]
    public async Task Progress_renews_the_claim()
    {
        await using var factory = await CreateAsync(sweep: false);
        var (jobId, manager) = await JobAndManagerAsync(factory);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        factory.Time.Advance(TimeSpan.FromMinutes(4));
        var progress = await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 10 });
        Assert.Equal(PlatformFactory.Start.AddMinutes(9), (await ManagementSession.JsonAsync(progress)).GetProperty("claimExpiresAt").GetDateTimeOffset());
        factory.Time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(0, await ExpireAsync(factory));
        Assert.Equal(HttpStatusCode.OK, (await job.GetAsync("/job")).StatusCode);

        factory.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await ExpireAsync(factory));
        Assert.Equal("available", await StateAsync(factory, jobId));
    }

    [Fact]
    public async Task Scheduled_sweep_drains_more_than_one_batch_without_expiring_renewed_claims()
    {
        await using var factory = await CreateAsync(sweep: false);
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var recipient = await Seed.MemberAsync(factory, "Other administrator", true);
        var expiredJobs = new List<Guid>();
        for (var i = 0; i <= 2 * JobCoordinator.SettlementBatchSize; i++)
        {
            var video = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [1]);
            var (_, jobId) = await StaffSeed.JobAsync(factory, video.Id, club.Coach.Id);
            if (i < 2)
            {
                await Seed.ExecuteAsync(factory, "UPDATE app.job SET attempt_count = 2 WHERE id = @jobId", new { jobId });
            }

            await manager.ClaimAsync(jobId);
            expiredJobs.Add(jobId);
        }

        var (_, liveJob) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (_, credential) = await manager.ClaimAsync(liveJob);
        using var live = StaffSession.For(factory, credential);
        factory.Time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(HttpStatusCode.OK, (await live.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 10 })).StatusCode);
        await Seed.ExecuteAsync(factory, "UPDATE app.job_attempt SET claimed_at = claimed_at - interval '1 minute' WHERE job_id = ANY(@ids)",
            new { ids = expiredJobs.Append(liveJob).ToArray() });
        Assert.Equal(JobCoordinator.SettlementBatchSize, await ExpireAsync(factory));
        await using var after = new PlatformFactory(factory.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        after.Time.Advance(TimeSpan.FromMinutes(4));
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        await WaitForAsync(async () => await Seed.QueryAsync<long>(after,
            "SELECT count(*) FROM app.job_attempt WHERE job_id = ANY(@ids) AND result = 'expired'",
            new { ids = expiredJobs.ToArray() }) == expiredJobs.Count);
        Assert.Equal(HttpStatusCode.OK, (await live.GetAsync("/job")).StatusCode);
        Assert.Equal(0, await ExpireAsync(after));
        Assert.Equal(4L, await EmailsAsync(after));
        Assert.Equal(2L, await Seed.QueryAsync<long>(after, """
            SELECT count(DISTINCT model->>'analysisId') FROM app.email_delivery
            WHERE template = 'job-failed' AND recipient = @Email
            """, new { recipient.Email }));
    }

    [Fact]
    public async Task Third_failed_or_expired_attempt_fails_the_job_and_emails_notifiable_administrators()
    {
        await using var factory = await CreateAsync(sweep: false);
        var (jobId, manager) = await JobAndManagerAsync(factory);
        var notified = await Seed.MemberAsync(factory, "Nora Notified", true);
        var muted = await Seed.MemberAsync(factory, "Mia Muted", true);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false WHERE id = @Id", new { muted.Id });
        await Seed.MemberAsync(factory, "Rex Revoked", true, Domain.Members.MemberStatus.Revoked);

        await manager.ClaimAsync(jobId);
        factory.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, await ExpireAsync(factory));

        var (_, second) = await manager.ClaimAsync(jobId);
        using (var job = StaffSession.For(factory, second))
        {
            Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "model crashed" })).StatusCode);
        }

        Assert.Equal("available", await StateAsync(factory, jobId));
        Assert.Equal(0L, await EmailsAsync(factory));

        var (_, third) = await manager.ClaimAsync(jobId);
        using (var job = StaffSession.For(factory, third))
        {
            Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", resourceNeedsUnmet = true })).StatusCode);
        }

        Assert.Equal("failed", await StateAsync(factory, jobId));
        Assert.Equal(3, await Seed.QueryAsync<int>(factory, "SELECT attempt_count FROM app.job WHERE id = @jobId", new { jobId }));
        Assert.Equal(
            "the Staff Manager couldn't provide the declared resources",
            await Seed.QueryAsync<string>(factory, "SELECT failure_reason FROM app.job WHERE id = @jobId", new { jobId }));
        Assert.Equal(HttpStatusCode.Conflict, (await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims")).StatusCode);

        var recipients = await Seed.QueryAsync<string[]>(
            factory, "SELECT array_agg(recipient::text) FROM app.email_delivery WHERE template = 'job-failed'");
        var administrator = await Seed.QueryAsync<string>(factory, "SELECT email::text FROM app.member WHERE display_name = 'Ada Admin'");
        Assert.Equal(
            new[] { administrator, notified.Email }.Order(StringComparer.OrdinalIgnoreCase),
            recipients.Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
    }

    private static Task<int> ExpireAsync(PlatformFactory factory) =>
        factory.Services.GetRequiredService<JobCoordinator>().ExpireStaleClaimsAsync(TestContext.Current.CancellationToken);

    private static Task<string> StateAsync(PlatformFactory factory, Guid jobId) =>
        Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId });

    private static Task<long> EmailsAsync(PlatformFactory factory) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery WHERE template = 'job-failed'");

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition wasn't met in time.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<(Guid JobId, StaffSession Manager)> JobAndManagerAsync(PlatformFactory factory)
    {
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        return (jobId, StaffSession.For(factory, registration.Secret));
    }

    /// <summary>With <paramref name="sweep"/> off, only the test expires claims, so time can be advanced without races.</summary>
    private Task<PlatformFactory> CreateAsync(bool sweep = true) =>
        PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            SmtpCaptureServer.UnreachablePort(),
            sweep ? null : new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
}
