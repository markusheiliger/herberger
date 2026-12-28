using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Outbox;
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
        using var session = manager;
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
        using var session = manager;
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        factory.Time.Advance(TimeSpan.FromMinutes(4));
        var externalClock = await job.SendAsync(
            HttpMethod.Post, "/job/progress", new { percent = 20, lastProgressAt = factory.Time.GetUtcNow().AddDays(1) });
        Assert.Equal(HttpStatusCode.BadRequest, externalClock.StatusCode);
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
    public async Task Third_failed_or_expired_attempt_fails_the_job_and_emails_notifiable_administrators()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Herberger:Jobs:ExpirySweepEnabled"] = "false",
            ["Herberger:Email:JobFailureRecipientsEnabled"] = "false",
        };
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), settings);
        var (jobId, manager) = await JobAndManagerAsync(factory);
        using var session = manager;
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
            Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" })).StatusCode);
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

        Assert.Equal(0L, await EmailsAsync(factory));
        var captured = await Seed.QueryAsync<string[]>(
            factory,
            """
            SELECT array_agg(m.email::text)
            FROM app.job_failure_recipient r JOIN app.member m ON m.id = r.member_id
            WHERE r.job_id = @jobId AND r.captured_at = @now AND r.enqueued_at IS NULL
            """,
            new { jobId, now = factory.Time.GetUtcNow() });
        var administrator = await Seed.QueryAsync<string>(factory, "SELECT email::text FROM app.member WHERE display_name = 'Ada Admin'");
        Assert.Equal(
            new[] { administrator, notified.Email }.Order(StringComparer.OrdinalIgnoreCase),
            captured.Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        await Seed.ExecuteAsync(factory,
            "UPDATE app.member SET notification_emails_enabled = NOT notification_emails_enabled WHERE id IN (@onId, @offId)",
            new { onId = notified.Id, offId = muted.Id });

        Assert.Equal(1, await EnqueuePageAsync(factory));
        Assert.Equal(1L, await EmailsAsync(factory));
        var dependencies = factory.Dependencies;
        await factory.DisposeAsync();

        await using var restarted = new PlatformFactory(dependencies, settings);
        restarted.Time.SetUtcNow(PlatformFactory.Start.AddMinutes(6));
        Assert.Equal(1, await EnqueuePageAsync(restarted));
        Assert.Equal(0, await EnqueuePageAsync(restarted));
        var recipients = await Seed.QueryAsync<string[]>(
            restarted, "SELECT array_agg(recipient::text) FROM app.email_delivery WHERE template = 'job-failed'");
        Assert.Equal(
            captured.Order(StringComparer.OrdinalIgnoreCase),
            recipients.Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
    }

    private static Task<int> EnqueuePageAsync(PlatformFactory factory) =>
        factory.Services.GetRequiredService<JobFailureRecipientsEnqueuer>().EnqueuePageAsync(1, TestContext.Current.CancellationToken);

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
