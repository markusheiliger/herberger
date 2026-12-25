using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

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
        var (jobId, session) = await JobAndManagerAsync(factory);
        using var manager = session;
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
        var (jobId, session) = await JobAndManagerAsync(factory);
        using var manager = session;
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        factory.Time.Advance(TimeSpan.FromMinutes(4));
        var progress = await job.SendAsync(HttpMethod.Post, "/job/progress", new
        {
            percent = 10,
            lastProgressAt = PlatformFactory.Start.AddYears(1),
            claimExpiresAt = PlatformFactory.Start.AddYears(1),
        });
        Assert.Equal(PlatformFactory.Start.AddMinutes(9), (await ManagementSession.JsonAsync(progress)).GetProperty("claimExpiresAt").GetDateTimeOffset());
        factory.Time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(0, await ExpireAsync(factory));
        Assert.Equal(HttpStatusCode.OK, (await job.GetAsync("/job")).StatusCode);

        factory.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await ExpireAsync(factory));
        Assert.Equal("available", await StateAsync(factory, jobId));
    }

    [Fact]
    public async Task Third_failed_or_expired_attempt_fails_the_job_and_emails_notifiable_administrators()
    {
        await using var factory = await CreateAsync(sweep: false);
        var (jobId, session) = await JobAndManagerAsync(factory);
        using var manager = session;
        var notified = await Seed.MemberAsync(factory, "Nora Notified", true);
        var muted = await Seed.MemberAsync(factory, "Mia Muted", true);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false WHERE id = @Id", new { muted.Id });
        await Seed.MemberAsync(factory, "Rex Revoked", true, Domain.Members.MemberStatus.Revoked);
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.member (id, email, display_name, is_administrator, status, security_stamp, invited_at)
            SELECT gen_random_uuid(), 'batch-' || n || '@example.test', 'Batch administrator', true, 'active', 'test', @Now
            FROM generate_series(1, 103) AS n
            """, new { Now = factory.Time.GetUtcNow() });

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

        var ct = TestContext.Current.CancellationToken;
        var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
        Assert.True(await coordinator.AnnounceJobFailuresAsync(ct));
        Assert.Equal(100L, await EmailsAsync(factory));
        await Seed.ExecuteAsync(factory, "ALTER TABLE app.email_delivery ADD CONSTRAINT test_stop_notices CHECK (template <> 'job-failed') NOT VALID");
        await Assert.ThrowsAsync<PostgresException>(() => coordinator.AnnounceJobFailuresAsync(ct));
        await Seed.ExecuteAsync(factory, "ALTER TABLE app.email_delivery DROP CONSTRAINT test_stop_notices");
        Assert.True(await coordinator.AnnounceJobFailuresAsync(ct));
        Assert.False(await coordinator.AnnounceJobFailuresAsync(ct));

        var recipients = await Seed.QueryAsync<string[]>(
            factory, "SELECT array_agg(recipient::text) FROM app.email_delivery WHERE template = 'job-failed'");
        var administrator = await Seed.QueryAsync<string>(factory, "SELECT email::text FROM app.member WHERE display_name = 'Ada Admin'");
        Assert.Equal(
            new[] { administrator, notified.Email }.Concat(Enumerable.Range(1, 103).Select(n => $"batch-{n}@example.test"))
                .Order(StringComparer.OrdinalIgnoreCase),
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
            sweep ? null : new Dictionary<string, string?>
            {
                ["Herberger:Jobs:ExpirySweepEnabled"] = "false",
                ["Herberger:Jobs:MaintenanceEnabled"] = "false",
            });
}
