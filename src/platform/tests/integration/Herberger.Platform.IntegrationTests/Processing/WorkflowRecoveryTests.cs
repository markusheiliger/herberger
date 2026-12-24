using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Recovery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// Work survives a Platform restart: stages, claims and results are kept, outcomes reported around the restart
/// advance their workflow exactly once, and workflows resume within 60 seconds of readiness (User Story 6
/// scenarios 1–4, SC-004, FR-027, FR-031).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class WorkflowRecoveryTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly byte[] _detections = Encoding.UTF8.GetBytes("""{"players":[]}""");
    private static readonly byte[] _overlay = [0, 0, 0, 24, 102, 116, 121, 112];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_analysis_start_is_retried_without_another_request(bool failAfterStart)
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await club.WaitForJobAsync(await club.RequestAsync(), "detection");

        await Seed.ExecuteAsync(factory, """
            CREATE SEQUENCE app.test_analysis_start_failure;
            CREATE FUNCTION app.fail_analysis_start_once() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('app.test_analysis_start_failure') = 1 THEN
                    RAISE EXCEPTION 'Injected transient analysis scheduling failure';
                END IF;
                RETURN NEW;
            END;
            $$;
            """);
        await Seed.ExecuteAsync(factory, failAfterStart
            ? """
              CREATE TRIGGER test_analysis_start_failure BEFORE UPDATE OF workflow_instance_id ON app.analysis
              FOR EACH ROW EXECUTE FUNCTION app.fail_analysis_start_once();
              """
            : """
              CREATE TRIGGER test_analysis_start_failure BEFORE INSERT ON wfc."Workflow"
              FOR EACH ROW EXECUTE FUNCTION app.fail_analysis_start_once();
              """);

        var analysisId = await club.RequestAsync();
        await club.WaitForJobAsync(analysisId, "detection");
        await AnalysisDriver.WaitForAsync(async () => await Seed.QueryAsync<string?>(factory,
            "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId }) is not null);
        Assert.Equal(2L, await Seed.QueryAsync<long>(factory, "SELECT last_value FROM app.test_analysis_start_failure"));
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, """SELECT count(*) FROM wfc."Workflow" WHERE "Reference" = @reference""",
            new { reference = analysisId.ToString("N") }));
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'detection'",
            new { analysisId }));
    }

    [Fact]
    public async Task A_lost_completion_and_a_failed_retry_are_recovered_while_the_host_runs()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            configureServices: services => services.AddSingleton<AttemptEndPublisher>(sp => new FlakyPublisher(
                sp.GetRequiredService<IWorkflowHost>(), sp.GetRequiredService<ILogger<AttemptEndPublisher>>())));
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        var publisher = Assert.IsType<FlakyPublisher>(factory.Services.GetRequiredService<AttemptEndPublisher>());
        publisher.FailFor(detection);
        var (_, credential) = await club.Manager.ClaimAsync(detection);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", _detections);

        var render = await club.WaitForJobAsync(analysisId, "render");
        Assert.True(publisher.Attempts >= 3);
        (_, credential) = await club.Manager.ClaimAsync(render);
        await AnalysisDriver.SucceedAsync(factory, credential, "overlay-video", _overlay);
        await club.WaitForStageAsync(analysisId, "completed");
        Assert.Equal(1L, await RenderJobsAsync(factory, analysisId));
        Assert.Equal(2L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId",
            new { analysisId }));
    }

    private sealed class FlakyPublisher(IWorkflowHost host, ILogger<AttemptEndPublisher> logger) : AttemptEndPublisher(host, logger)
    {
        private Guid _job;
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public void FailFor(Guid job) => _job = job;

        protected override Task PublishAsync(Guid jobId, AttemptEndedData outcome) =>
            jobId == _job && Interlocked.Increment(ref _attempts) <= 2
                ? Task.FromException(new IOException("Injected transient Workflow Core publish failure."))
                : base.PublishAsync(jobId, outcome);
    }

    [Fact]
    public async Task Repeated_shutdown_of_a_running_workflow_host_succeeds()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await club.WaitForJobAsync(await club.RequestAsync(), "detection");

        var reconciler = factory.Services.GetServices<IHostedService>().OfType<StartupReconciler>().Single();
        var cancellationToken = TestContext.Current.CancellationToken;
        await reconciler.StopAsync(cancellationToken);
        await reconciler.StopAsync(cancellationToken);
        Assert.True(reconciler.ExecuteTask?.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Analyses_keep_their_stage_and_results_and_continue_after_a_restart()
    {
        Guid waiting, claimed, completed, stale, failed, withdrawn;
        Guid claimedJob, staleJob, overlayId;
        string claimedCredential, managerSecret;
        PlatformDependencies dependencies;
        SeededMember coach;
        TerminalAnalysis failedBefore, withdrawnBefore;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;
            managerSecret = (await StaffSeed.ManagerAsync(before, club.Administrator.Id)).Secret;

            waiting = await club.RequestAsync();
            await club.WaitForJobAsync(waiting, "detection");

            claimed = await club.RequestAsync();
            claimedJob = await club.WaitForJobAsync(claimed, "detection");
            (_, claimedCredential) = await club.Manager.ClaimAsync(claimedJob);

            stale = await club.RequestAsync();
            staleJob = await club.WaitForJobAsync(stale, "detection");
            await club.Manager.ClaimAsync(staleJob);

            completed = await club.RequestAsync();
            var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "detection"));
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            var (_, render) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "render"));
            await AnalysisDriver.SucceedAsync(before, render, "overlay-video", _overlay);
            await club.WaitForStageAsync(completed, "completed");
            overlayId = await Seed.QueryAsync<Guid>(
                before, "SELECT id FROM app.artifact WHERE analysis_id = @completed AND kind = 'overlay-video'", new { completed });

            before.Time.Advance(TimeSpan.FromSeconds(10));
            failed = await club.RequestAsync();
            await club.FailAsync(await club.WaitForJobAsync(failed, "detection"), 3);
            await club.WaitForStageAsync(failed, "failed");
            await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(before, failed) == WorkflowStatus.Complete);
            failedBefore = await TerminalAsync(before, failed);
            Assert.Equal("failed", failedBefore.Stage);
            Assert.Equal(before.Time.GetUtcNow().UtcDateTime, failedBefore.StageChangedAt);
            Assert.Equal(Analysis.DetectionFailedReason, failedBefore.FailureReason);
            Assert.Equal("failed", failedBefore.JobState);
            Assert.Equal(1L, failedBefore.Jobs);
            Assert.Equal(3L, failedBefore.Attempts);
            Assert.Equal(1L, failedBefore.Workflows);

            // Archive a separate match so the existing active cases can still resume.
            var archivedMatch = await MediaSeed.MatchAsync(before, club.TeamId, coach.Id, "Archived match");
            var archivedVideo = await MediaSeed.AcceptedVideoAsync(before, archivedMatch, coach.Id, [1, 2, 3]);
            using var requested = await club.Coach.SendAsync(HttpMethod.Post, $"/videos/{archivedVideo.Id}/analyses");
            Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
            withdrawn = (await ManagementSession.JsonAsync(requested)).GetProperty("analysisId").GetGuid();
            await club.Manager.ClaimAsync(await club.WaitForJobAsync(withdrawn, "detection"));
            before.Time.Advance(TimeSpan.FromSeconds(10));
            using var archived = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{archivedMatch}/archive");
            Assert.True(archived.IsSuccessStatusCode, $"Archiving the match returned {archived.StatusCode}.");
            await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(before, withdrawn) == WorkflowStatus.Complete);
            withdrawnBefore = await TerminalAsync(before, withdrawn);
            Assert.Equal("withdrawn", withdrawnBefore.Stage);
            Assert.Equal(before.Time.GetUtcNow().UtcDateTime, withdrawnBefore.StageChangedAt);
            Assert.Null(withdrawnBefore.FailureReason);
            Assert.Equal("withdrawn", withdrawnBefore.JobState);
            Assert.Equal(1L, withdrawnBefore.Jobs);
            Assert.Equal(1L, withdrawnBefore.Attempts);
            Assert.Equal(1L, withdrawnBefore.Workflows);
        }

        await using var after = Restart(dependencies);
        var clock = await StartAtReadinessAsync(after);
        using var coachClient = await ClientSession.SignInAsync(after, coach);

        Assert.Equal("waiting", await StageAsync(after, waiting));
        Assert.Equal("detecting", await StageAsync(after, claimed));
        Assert.Equal("detecting", await StageAsync(after, stale));
        Assert.Equal("completed", await StageAsync(after, completed));
        using var overlay = await coachClient.GetAsync($"/artifacts/{overlayId}");
        Assert.Equal(HttpStatusCode.OK, overlay.StatusCode);
        Assert.Equal("video/mp4", overlay.Content.Headers.ContentType?.MediaType);
        Assert.Equal(_overlay, await overlay.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        using var manager = StaffSession.For(after, managerSecret);
        await manager.ClaimAsync(await Seed.QueryAsync<Guid>(
            after, "SELECT id FROM app.job WHERE analysis_id = @waiting AND kind = 'detection'", new { waiting }));
        Assert.Equal("detecting", await StageAsync(after, waiting));

        // The Manager that held the claim reports after the restart; the workflow continues.
        await AnalysisDriver.SucceedAsync(after, claimedCredential, "detection-results", _detections);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, claimed) == "rendering");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The workflow resumed after {clock.Elapsed}.");
        Assert.Equal(1L, await RenderJobsAsync(after, claimed));

        // The Manager that never returns loses its claim under the normal 5-minute rule.
        after.Time.Advance(TimeSpan.FromMinutes(5));
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob }) == "available");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "waiting");

        Assert.Equal(failedBefore, await TerminalAsync(after, failed));
        Assert.Equal(withdrawnBefore, await TerminalAsync(after, withdrawn));
        Assert.Equal(WorkflowStatus.Complete, await AnalysisDriver.WorkflowStatusAsync(after, failed));
        Assert.Equal(WorkflowStatus.Complete, await AnalysisDriver.WorkflowStatusAsync(after, withdrawn));
    }

    [Fact]
    public async Task An_outcome_reported_around_a_restart_advances_its_workflow_once()
    {
        Guid analysisId, uploadId, unstarted;
        string credential;
        PlatformDependencies dependencies;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            var detectionId = await club.WaitForJobAsync(analysisId, "detection");
            var (_, detector) = await club.Manager.ClaimAsync(detectionId);
            await AnalysisDriver.SucceedAsync(before, detector, "detection-results", _detections);
            var jobId = await club.WaitForJobAsync(analysisId, "render");
            var (attemptId, renderCredential) = await club.Manager.ClaimAsync(jobId);
            credential = renderCredential;
            using var beforeJob = StaffSession.For(before, credential);
            uploadId = await beforeJob.UploadArtifactAsync("overlay-video", _overlay);

            // The Platform stops after storing the outcome but before announcing it to the workflow.
            var now = PlatformFactory.Start;
            var payload = JsonSerializer.Serialize(new { result = "succeeded", artifactUploadIds = new[] { uploadId }, resourceNeedsUnmet = false, reportedAt = now });
            await Seed.ExecuteAsync(
                before,
                """
                UPDATE app.job_attempt SET ended_at = @now, result = 'succeeded',
                    outcome_payload = CAST(@payload AS jsonb)
                WHERE id = @attemptId;
                UPDATE app.job SET state = 'succeeded', version = version + 1 WHERE id = @jobId;
                -- A wall-clock correction can make detection look newer than rendering.
                UPDATE app.job SET created_at = @now + interval '1 second' WHERE id = @detectionId;
                """,
                new { attemptId, jobId, detectionId, now, payload });

            // And it stops after storing a request but before starting its workflow.
            unstarted = Guid.NewGuid();
            await Seed.ExecuteAsync(
                before,
                "INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at) VALUES (@unstarted, @VideoId, @Id, 'waiting', @now, @now)",
                new { unstarted, club.VideoId, club.CoachMember.Id, now = PlatformFactory.Start });
        }

        await using var after = Restart(dependencies);
        var clock = await StartAtReadinessAsync(after);
        await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(after, analysisId) == WorkflowStatus.Complete);
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job WHERE analysis_id = @unstarted AND kind = 'detection'", new { unstarted }) == 1);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"Workflows resumed after {clock.Elapsed}.");

        // Reporting the same outcome again after the restart changes nothing.
        using var job = StaffSession.For(after, credential);
        using var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal("completed", await StageAsync(after, analysisId));
        Assert.Equal(1L, await Seed.QueryAsync<long>(
            after, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'overlay-video'", new { analysisId }));
        Assert.NotNull(await Seed.QueryAsync<string?>(after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @unstarted", new { unstarted }));
    }

    [Fact]
    public async Task Persisted_background_work_runs_after_readiness_without_waiting_for_a_timer_tick()
    {
        await using var smtp = new SmtpCaptureServer();
        var ct = TestContext.Current.CancellationToken;
        const string recipient = "restart@example.org";
        Guid jobId, uploadId;
        PlatformDependencies dependencies;

        await using (var before = await PlatformFactory.CreateAsync(
            postgres, objectStore, smtp.Port, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            jobId = await club.WaitForJobAsync(await club.RequestAsync(), "detection");
            await club.Manager.ClaimAsync(jobId);
            using var upload = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/videos/uploads",
                new { fileName = "abandoned.mkv", sizeBytes = 4L, contentType = "video/x-matroska" });
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            uploadId = (await ManagementSession.JsonAsync(upload)).GetProperty("uploadId").GetGuid();

            var outbox = before.Services.GetRequiredService<EmailOutbox>();
            await before.Services.GetRequiredService<PlatformDatabase>().WriteAsync(
                s => outbox.EnqueueAsync(s, EmailTemplate.Invitation, recipient,
                    new Dictionary<string, string?> { ["displayName"] = "Restart", ["token"] = "test-invitation" }, ct), ct);
            await Seed.ExecuteAsync(before, "DELETE FROM app.club");
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Email:DispatcherEnabled"] = "true" });
        // Only time spent offline passes. No fake-clock ticks are delivered to the new host.
        after.Time.Advance(TimeSpan.FromHours(25));
        using var client = after.CreateClient();
        using var notReady = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        Assert.Equal(("claimed", "open", "queued"), await BackgroundStateAsync());
        Assert.Empty(smtp.Messages);

        await after.Services.GetRequiredService<PlatformDatabase>().WriteAsync(
            s => new EnsureClubCommand(Guid.NewGuid(), "Test Club", after.Time.GetUtcNow()).ExecuteAsync(s, ct), ct);

        await AnalysisDriver.WaitForAsync(async () => await BackgroundStateAsync() == ("available", "aborted", "sent"));
        Assert.Equal(recipient, Assert.Single(smtp.Messages).To.Mailboxes.Single().Address);

        Task<(string Job, string Upload, string Email)> BackgroundStateAsync() =>
            Seed.QueryAsync<(string, string, string)>(after,
                """
                SELECT (SELECT state FROM app.job WHERE id = @jobId),
                       (SELECT status FROM app.upload_session WHERE id = @uploadId),
                       (SELECT status FROM app.email_delivery WHERE recipient = @recipient)
                """,
                new { jobId, uploadId, recipient });
    }

    private static async Task<Stopwatch> StartAtReadinessAsync(PlatformFactory factory)
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Stopwatch.StartNew();
    }

    private static PlatformFactory Restart(PlatformDependencies dependencies) =>
        new(dependencies, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "true" });

    private static Task<string> StageAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private sealed record TerminalAnalysis(string Stage, DateTime StageChangedAt, string? FailureReason,
        string WorkflowId, string JobState, long Jobs, long Attempts, long Workflows);

    private static Task<TerminalAnalysis> TerminalAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<TerminalAnalysis>(factory,
            """
            SELECT a.stage, a.stage_changed_at AS "StageChangedAt", a.failure_reason AS "FailureReason",
                   a.workflow_instance_id AS "WorkflowId", j.state AS "JobState",
                   (SELECT count(*) FROM app.job WHERE analysis_id = a.id) AS "Jobs",
                   (SELECT count(*) FROM app.job_attempt WHERE job_id = j.id) AS "Attempts",
                   (SELECT count(*) FROM wfc."Workflow" WHERE "Reference" = @reference) AS "Workflows"
            FROM app.analysis a JOIN app.job j ON j.analysis_id = a.id AND j.kind = 'detection'
            WHERE a.id = @analysisId
            """,
            new { analysisId, reference = analysisId.ToString("N") });

    private static Task<long> RenderJobsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId });
}
