using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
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
    private static readonly Dictionary<string, string?> _manualMaintenance = new()
    {
        ["Herberger:Jobs:ExpirySweepEnabled"] = "false",
        ["Herberger:Jobs:MaintenanceEnabled"] = "false",
    };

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
    public async Task Claim_waiting_for_the_job_lock_gets_five_minutes_from_grant()
    {
        await using var factory = await CreateAsync(sweep: false);
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var ct = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? pendingClaim = null;
        await database.WriteAsync(async session =>
        {
            Assert.NotNull(await new GetJobForUpdateQuery(jobId).ExecuteAsync(session, ct));
            var blocker = session.Connection.ProcessID;
            var claim = manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
            pendingClaim = claim;
            await WaitForAsync(async () =>
            {
                Assert.False(claim.IsCompleted, "The claim must wait for the job lock.");
                return await IsBlockedByAsync(factory, blocker);
            });
            factory.Time.Advance(TimeSpan.FromMinutes(6));
        }, ct);

        var grantedAt = factory.Time.GetUtcNow();
        using var response = await pendingClaim!;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var grant = await ManagementSession.JsonAsync(response);
        var attemptId = grant.GetProperty("attemptId").GetGuid();
        Assert.Equal(grantedAt + JobAttempt.ClaimLifetime, grant.GetProperty("claimExpiresAt").GetDateTimeOffset());
        Assert.Equal(grantedAt.UtcDateTime, await Seed.QueryAsync<DateTime>(
            factory, "SELECT claimed_at FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
        Assert.Equal(("detecting", grantedAt.UtcDateTime), await Seed.QueryAsync<(string Stage, DateTime ChangedAt)>(
            factory, "SELECT stage, stage_changed_at FROM app.analysis WHERE id = @analysisId", new { analysisId }));

        factory.Time.Advance(JobAttempt.ClaimLifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(0, await ExpireAsync(factory));
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, await ExpireAsync(factory));
        Assert.Equal("available", await StateAsync(factory, jobId));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Withdrawal_waiting_for_a_claim_or_retryable_outcome_leaves_no_live_claim(bool retryableOutcome)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync(sweep: false);
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = retryableOutcome ? await manager.ClaimAsync(jobId) : (Guid.Empty, string.Empty);
        using var currentJob = retryableOutcome ? StaffSession.For(factory, credential) : null;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? staff = null;
        Task? withdrawal = null;
        await database.WriteAsync(async session =>
        {
            if (retryableOutcome)
            {
                await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, ct);
            }
            else
            {
                Assert.NotNull(await new GetJobForUpdateQuery(jobId).ExecuteAsync(session, ct));
            }

            var blocker = session.Connection.ProcessID;
            staff = retryableOutcome
                ? currentJob!.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "Retryable failure" })
                : manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
            var staffPid = 0;
            await WaitForAsync(async () =>
            {
                staffPid = await BlockedProcessAsync(factory, blocker);
                return staffPid != 0;
            });

            if (!retryableOutcome)
            {
                factory.Time.Advance(TimeSpan.FromMinutes(6));
            }

            withdrawal = database.WriteAsync(
                s => WithdrawAnalysisCommand.ForAnalysis(analysisId, factory.Time.GetUtcNow()).ExecuteAsync(s, ct), ct);
            var withdrawalPid = 0;
            await WaitForAsync(async () =>
            {
                withdrawalPid = await BlockedProcessAsync(factory, staffPid);
                return withdrawalPid != 0;
            });
            var lockStatement = await Seed.QueryAsync<string>(factory,
                "SELECT query FROM pg_stat_activity WHERE pid = @withdrawalPid", new { withdrawalPid });
            Assert.StartsWith("SELECT count(*)", lockStatement, StringComparison.OrdinalIgnoreCase);
        }, ct);

        await withdrawal!.WaitAsync(TimeSpan.FromSeconds(15), ct);
        using var response = await staff!.WaitAsync(TimeSpan.FromSeconds(15), ct);
        Assert.Equal(retryableOutcome ? HttpStatusCode.OK : HttpStatusCode.Created, response.StatusCode);
        if (!retryableOutcome)
        {
            var grant = await ManagementSession.JsonAsync(response);
            attemptId = grant.GetProperty("attemptId").GetGuid();
            credential = grant.GetProperty("jobCredential").GetString()!;
            Assert.Equal(factory.Time.GetUtcNow() + JobAttempt.ClaimLifetime, grant.GetProperty("claimExpiresAt").GetDateTimeOffset());
        }

        Assert.Equal("withdrawn", await Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId }));
        Assert.Equal("withdrawn", await StateAsync(factory, jobId));
        Assert.Equal(retryableOutcome ? "failed" : "withdrawn", await Seed.QueryAsync<string>(
            factory, "SELECT result FROM app.job_attempt WHERE id = @attemptId AND ended_at IS NOT NULL", new { attemptId }));
        using var job = StaffSession.For(factory, credential);
        using var denied = await job.GetAsync("/job");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Theory]
    [InlineData(1, "available", false)]
    [InlineData(Job.MaxAttempts, "failed", false)]
    [InlineData(1, "available", true)]
    public async Task Release_at_the_deadline_is_denied_before_the_sweep(int attemptNumber, string settledState, bool waitsForLock)
    {
        await using var factory = await CreateAsync(sweep: false);
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        for (var i = 1; i < attemptNumber; i++)
        {
            var (previousId, previousCredential) = await manager.ClaimAsync(jobId);
            using var previousJob = StaffSession.For(factory, previousCredential);
            factory.Time.Advance(TimeSpan.FromMinutes(4));
            using var progress = await previousJob.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 10 });
            Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
            factory.Time.Advance(TimeSpan.FromMinutes(4));
            using var released = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{previousId}");
            Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        }

        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        if (attemptNumber > 1)
        {
            using var job = StaffSession.For(factory, credential);
            factory.Time.Advance(TimeSpan.FromMinutes(4));
            using var progress = await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 10 });
            Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        }

        using var denied = await ReleaseAtDeadlineAsync(factory, manager, attemptId, waitsForLock);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(denied);
        var problem = await ManagementSession.JsonAsync(denied);
        Assert.Equal("No open claim could be released. Check the claim reference saved by this Staff Manager before retrying.",
            problem.GetProperty("detail").GetString());
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.access_denial"));
        Assert.Equal(
            ("manager", registration.Id, "DELETE /api/staff/v1/manager/claims/{attemptId:guid}", "out-of-scope"),
            await Seed.QueryAsync<(string Kind, Guid CallerId, string Operation, string Reason)>(
                factory, "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial"));
        Assert.Equal("claimed", await StateAsync(factory, jobId));
        Assert.True(await Seed.QueryAsync<bool>(
            factory, "SELECT ended_at IS NULL FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));

        Assert.Equal(1, await ExpireAsync(factory));
        Assert.Equal(settledState, await StateAsync(factory, jobId));
        Assert.Equal(
            ("expired", JobAttempt.ExpiredReason),
            await Seed.QueryAsync<(string Result, string Reason)>(
                factory, "SELECT result, failure_reason FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
    }

    private static async Task<HttpResponseMessage> ReleaseAtDeadlineAsync(
        PlatformFactory factory, StaffSession manager, Guid attemptId, bool waitsForLock)
    {
        var path = $"/manager/claims/{attemptId}";
        if (!waitsForLock)
        {
            factory.Time.Advance(JobAttempt.ClaimLifetime);
            return await manager.SendAsync(HttpMethod.Delete, path);
        }

        var ct = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        factory.Time.Advance(JobAttempt.ClaimLifetime - TimeSpan.FromSeconds(1));
        Task<HttpResponseMessage>? release = null;
        await database.WriteAsync(async session =>
        {
            await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, ct);
            var blocker = session.Connection.ProcessID;
            var pendingRelease = manager.SendAsync(HttpMethod.Delete, path);
            release = pendingRelease;
            await WaitForAsync(async () =>
            {
                Assert.False(pendingRelease.IsCompleted, "The release must wait for the attempt lock.");
                return await IsBlockedByAsync(factory, blocker);
            });
            factory.Time.Advance(TimeSpan.FromSeconds(2));
        }, ct);
        return await release!;
    }

    private static async Task<bool> IsBlockedByAsync(PlatformFactory factory, int blocker) =>
        await BlockedProcessAsync(factory, blocker) != 0;

    private static Task<int> BlockedProcessAsync(PlatformFactory factory, int blocker, int excluded = 0) =>
        Seed.QueryAsync<int>(factory, """
            SELECT COALESCE((SELECT pid FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND pid <> @excluded AND @blocker = ANY(pg_blocking_pids(pid))
                LIMIT 1), 0)
            """, new { blocker, excluded });

    [Fact]
    public async Task Staff_diagnostics_are_not_exposed_in_management_history_or_job_failure_email()
    {
        const string diagnostic = "Synthetic private diagnostic in /internal/worker.py";
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port, _manualMaintenance);
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        for (var i = 0; i < Job.MaxAttempts; i++)
        {
            var (attemptId, credential) = await manager.ClaimAsync(jobId);
            using var job = StaffSession.For(factory, credential);
            using var reported = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = diagnostic });
            Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
            Assert.Equal(JobAttempt.DefaultFailureReason, (await ManagementSession.JsonAsync(reported)).GetProperty("failureReason").GetString());
            using var replay = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", resourceNeedsUnmet = true });
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(await reported.Content.ReadAsStringAsync(ct), await replay.Content.ReadAsStringAsync(ct));

            // Include a reason recorded before the Platform stopped storing Staff diagnostics.
            if (i == Job.MaxAttempts - 1)
            {
                await Seed.ExecuteAsync(factory, """
                    UPDATE app.job_attempt SET failure_reason = @diagnostic WHERE id = @attemptId;
                    UPDATE app.job SET failure_reason = @diagnostic WHERE id = @jobId;
                    """, new { diagnostic, attemptId, jobId });
            }
        }

        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        using var history = await admin.GetAsync($"/staff-managers/{registration.Id}/attempts");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.DoesNotContain(diagnostic, await history.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        var attempts = (await ManagementSession.JsonAsync(history)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(Job.MaxAttempts, attempts.Length);
        Assert.All(attempts, attempt => Assert.Equal(JobAttempt.DefaultFailureReason, attempt.GetProperty("failureReason").GetString()));

        Assert.True(await factory.Services.GetRequiredService<JobCoordinator>().AnnounceJobFailuresAsync(ct));
        Assert.Equal(JobAttempt.DefaultFailureReason, await Seed.QueryAsync<string>(
            factory, "SELECT model ->> 'failureReason' FROM app.email_delivery WHERE template = 'job-failed'"));

        await Seed.ExecuteAsync(factory, """
            UPDATE app.email_delivery SET model = jsonb_set(model, '{failureReason}', to_jsonb(@diagnostic::text))
            WHERE template = 'job-failed'
            """, new { diagnostic });
        Assert.Equal(1, await factory.Services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(ct));
        var mail = Assert.Single(smtp.Messages);
        Assert.Contains("check the Staff Manager's logs", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostic, mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostic, mail.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Final_job_failure_notifies_event_time_administrators_once_across_batches_and_restart()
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
            SELECT ('ffffffff-ffff-ffff-ffff-' || lpad(n::text, 12, '0'))::uuid,
                'batch-' || n || '@example.test', 'Batch administrator', n <> 105, 'active', 'test', @Now
            FROM generate_series(1, 105) AS n;
            UPDATE app.member SET notification_emails_enabled = false WHERE email = 'batch-104@example.test';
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

        await Seed.ExecuteAsync(factory, """
            UPDATE app.member SET notification_emails_enabled = false WHERE id = @NotifiedId;
            UPDATE app.member SET notification_emails_enabled = true WHERE id = @MutedId;
            """, new { NotifiedId = notified.Id, MutedId = muted.Id });

        var ct = TestContext.Current.CancellationToken;
        var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
        Assert.True(await coordinator.AnnounceJobFailuresAsync(ct));
        Assert.Equal(100L, await EmailsAsync(factory));
        await Seed.ExecuteAsync(factory, """
            UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE email = 'batch-101@example.test';
            UPDATE app.member SET is_administrator = false WHERE email = 'batch-102@example.test';
            UPDATE app.member SET notification_emails_enabled = false WHERE email = 'batch-103@example.test';
            UPDATE app.member SET notification_emails_enabled = true WHERE email = 'batch-104@example.test';
            UPDATE app.member SET is_administrator = true WHERE email = 'batch-105@example.test';
            """);
        await Seed.ExecuteAsync(factory, "ALTER TABLE app.email_delivery ADD CONSTRAINT test_stop_notices CHECK (template <> 'job-failed') NOT VALID");
        await Assert.ThrowsAsync<PostgresException>(() => coordinator.AnnounceJobFailuresAsync(ct));
        Assert.Equal(100L, await EmailsAsync(factory));
        await Seed.ExecuteAsync(factory, "ALTER TABLE app.email_delivery DROP CONSTRAINT test_stop_notices");

        var dependencies = factory.Dependencies;
        await factory.DisposeAsync();
        await using var restarted = new PlatformFactory(dependencies, _manualMaintenance);
        coordinator = restarted.Services.GetRequiredService<JobCoordinator>();
        Assert.True(await coordinator.AnnounceJobFailuresAsync(ct));
        Assert.False(await coordinator.AnnounceJobFailuresAsync(ct));

        var recipients = await Seed.QueryAsync<string[]>(
            restarted, "SELECT array_agg(recipient::text) FROM app.email_delivery WHERE template = 'job-failed'");
        var administrator = await Seed.QueryAsync<string>(restarted, "SELECT email::text FROM app.member WHERE display_name = 'Ada Admin'");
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
            sweep ? null : _manualMaintenance);
}
