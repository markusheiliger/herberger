using System.Diagnostics;
using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task Large_archives_withdraw_immediately_and_drain_wakeups_after_restart_without_ticks()
    {
        const int syntheticJobs = 8 * WithdrawalWakeups.BatchSize;
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        Guid analysisId;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:WithdrawalWakeupsEnabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            var workflowJob = await club.WaitForJobAsync(analysisId, "detection");
            var workflowId = await Seed.QueryAsync<string>(before,
                "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId });
            var persistence = before.Services.GetRequiredService<IPersistenceProvider>();
            await AnalysisDriver.WaitForAsync(async () => (await persistence.GetWorkflowInstance(workflowId, ct))
                .ExecutionPointers.Any(pointer => pointer.EventName == JobCoordinator.AttemptEndedEvent &&
                    pointer.EventKey == workflowJob.ToString("N") && !pointer.EventPublished));
            await Seed.ExecuteAsync(before,
                """
                WITH analyses AS (
                    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
                    SELECT gen_random_uuid(), @VideoId, @coachId, 'waiting', @now, @now
                    FROM generate_series(1, @syntheticJobs)
                    RETURNING id
                )
                INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
                SELECT gen_random_uuid(), id, 'detection', 1, 512, false, 'available', @now FROM analyses;
                """, new { club.VideoId, coachId = club.CoachMember.Id, now = PlatformFactory.Start, syntheticJobs });

            using var archived = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/archive");
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
            Assert.Equal(syntheticJobs + 1L, await Seed.QueryAsync<long>(before, "SELECT count(*) FROM app.analysis WHERE stage = 'withdrawn'"));
            Assert.Equal(syntheticJobs + 1L, await Seed.QueryAsync<long>(before, "SELECT count(*) FROM app.job WHERE state = 'withdrawn'"));
            Assert.Equal(syntheticJobs + 1L, await Seed.QueryAsync<long>(before, "SELECT count(*) FROM app.withdrawal_wakeup"));
            // Put the persisted workflow's wakeup in the final batch so settling it requires draining the backlog.
            await Seed.ExecuteAsync(before, "UPDATE app.withdrawal_wakeup SET not_before = @earlier WHERE job_id <> @workflowJob",
                new { earlier = PlatformFactory.Start.AddSeconds(-1), workflowJob });
            Assert.Equal(WorkflowStatus.Runnable, await AnalysisDriver.WorkflowStatusAsync(before, analysisId));
        }

        await using var after = Restart(dependencies);
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        // Leave the maintenance clock fixed. The wall-clock bound also excludes the old real-time timer.
        var elapsed = Stopwatch.StartNew();
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var remaining = await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.withdrawal_wakeup");
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(6), $"{remaining} withdrawal wakeups remain after the startup drain.");
            return remaining == 0;
        });
        await AnalysisDriver.WaitForAsync(async () =>
            await AnalysisDriver.WorkflowStatusAsync(after, analysisId) == WorkflowStatus.Complete);
        Assert.Equal(PlatformFactory.Start, after.Time.GetUtcNow());
    }

    [Fact]
    public async Task Transient_workflow_submission_and_publication_failures_recover_without_restarting()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await Seed.ExecuteAsync(factory, """
                ALTER TABLE wfc."Workflow" ADD CONSTRAINT test_stop_submission CHECK ("WorkflowDefinitionId" <> 'analysis') NOT VALID
                """);
        var analysisId = await club.RequestAsync();
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId }));
        await Seed.ExecuteAsync(factory, """ALTER TABLE wfc."Workflow" DROP CONSTRAINT test_stop_submission""");

        await AdvanceReconciliationUntilAsync(factory, async () => await Seed.QueryAsync<string?>(factory,
            "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId }) is not null);
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, """
                SELECT count(*) FROM wfc."Workflow" WHERE "Reference" = @reference
                """, new { reference = analysisId.ToString("N") }));
        var (_, credential) = await club.Manager.ClaimAsync(detection);
        await BlockOutcomeEventsAsync(factory);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", _detections);
        Assert.Equal("detecting", await StageAsync(factory, analysisId));
        Assert.Equal(0L, await RenderJobsAsync(factory, analysisId));

        await AllowOutcomeEventsAsync(factory);
        await AdvanceReconciliationUntilAsync(factory, async () => await RenderJobsAsync(factory, analysisId) == 1);
        Assert.Equal(1L, await RenderJobsAsync(factory, analysisId));
    }

    [Fact]
    public async Task Transient_workflow_startup_failure_rolls_back_workers_and_resumes_persisted_work()
    {
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        Guid analysisId;
        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            var detection = await club.WaitForJobAsync(analysisId, "detection");
            var (_, credential) = await club.Manager.ClaimAsync(detection);
            await BlockOutcomeEventsAsync(before);
            await AnalysisDriver.SucceedAsync(before, credential, "detection-results", _detections);
        }

        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var partiallyStartedActive = 0;
        var laterWorkerActive = 0;
        var starts = 0;
        await using var after = new PlatformFactory(dependencies, configureServices: services =>
        {
            services.AddSingleton<IBackgroundTask>(new StartupProbe(
                () => Assert.Equal(0, Interlocked.Exchange(ref active, 1)),
                () => Assert.Equal(1, Interlocked.Exchange(ref active, 0))));
            services.AddSingleton<IBackgroundTask>(new StartupProbe(() =>
            {
                Assert.Equal(0, Interlocked.Exchange(ref partiallyStartedActive, 1));
                if (Interlocked.Increment(ref starts) == 1)
                {
                    throw new TimeoutException("The test dependency is temporarily unavailable.");
                }
            }, () =>
            {
                Assert.Equal(1, Interlocked.Exchange(ref partiallyStartedActive, 0));
                stopped.TrySetResult();
            }));
            services.AddSingleton<IBackgroundTask>(new StartupProbe(() =>
            {
                Assert.Equal(0, Interlocked.Exchange(ref laterWorkerActive, 1));
                restarted.TrySetResult();
            }, () => Assert.Equal(1, Interlocked.Exchange(ref laterWorkerActive, 0))));
        });
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var clock = Stopwatch.StartNew();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        Assert.Equal("detecting", await StageAsync(after, analysisId));
        Assert.Equal(0L, await RenderJobsAsync(after, analysisId));

        await AllowOutcomeEventsAsync(after);
        await restarted.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        await AnalysisDriver.WaitForAsync(async () => await RenderJobsAsync(after, analysisId) == 1);
        Assert.Equal(2, Volatile.Read(ref starts));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"Work resumed after {clock.Elapsed}.");
    }

    [Fact]
    public async Task Detection_to_render_handoff_replays_when_the_application_commits_before_the_workflow_checkpoint()
    {
        PlatformDependencies dependencies;
        Guid analysisId, detection, render;
        SeededMember coach;
        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;
            analysisId = await club.RequestAsync();
            detection = await club.WaitForJobAsync(analysisId, "detection");
            await AnalysisDriver.WaitForAsync(async () => await CheckpointJobAsync(before, analysisId) == detection);
            var (_, credential) = await club.Manager.ClaimAsync(detection);
            await BlockOutcomeEventsAsync(before);
            await AnalysisDriver.SucceedAsync(before, credential, "detection-results", _detections);

            var step = before.Services.GetRequiredService<SettleJobStep>();
            step.Data = new AnalysisData { AnalysisId = analysisId, JobId = detection };
            await step.RunAsync(new StepExecutionContext());
            render = await club.WaitForJobAsync(analysisId, "render");
            Assert.Equal(detection, await CheckpointJobAsync(before, analysisId));
        }

        await using var after = Restart(dependencies);
        await AllowOutcomeEventsAsync(after);
        await AnalysisDriver.WaitForAsync(async () => await CheckpointJobAsync(after, analysisId) == render);
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal(1L, await Seed.QueryAsync<long>(after,
            "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'detection-results'", new { analysisId }));
        var managerRegistration = await StaffSeed.ManagerAsync(after, coach.Id);
        using var manager = StaffSession.For(after, managerRegistration.Secret);
        var (_, overlay) = await manager.ClaimAsync(render);
        await AnalysisDriver.SucceedAsync(after, overlay, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, analysisId) == "completed");
    }

    [Fact]
    public async Task Analyses_keep_their_stage_and_results_and_continue_after_a_restart()
    {
        Guid waiting, claimed, completed, stale, rendering, failed, withdrawn;
        Guid claimedJob, staleJob, renderingJob;
        (Guid Detections, Guid Overlay) completedArtifacts;
        string claimedCredential, rendererCredential;
        string renderingBefore, failedBefore, withdrawnBefore;
        byte[] overlayContent = [0, 0, 0, 24, 102, 116, 121, 112];
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        SeededMember coach;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;

            waiting = await club.RequestAsync();
            await club.WaitForJobAsync(waiting, "detection");

            claimed = await club.RequestAsync();
            claimedJob = await club.WaitForJobAsync(claimed, "detection");
            (_, claimedCredential) = await club.Manager.ClaimAsync(claimedJob);

            stale = await club.RequestAsync();
            staleJob = await club.WaitForJobAsync(stale, "detection");
            await club.Manager.ClaimAsync(staleJob);

            rendering = await club.RequestAsync();
            await StartRenderAsync(rendering);
            renderingJob = await club.WaitForJobAsync(rendering, "render");
            (_, rendererCredential) = await club.Manager.ClaimAsync(renderingJob);
            await AnalysisDriver.WaitForAsync(async () => await CheckpointJobAsync(before, rendering) == renderingJob);

            completed = await club.RequestAsync();
            await StartRenderAsync(completed);
            var (_, render) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "render"));
            await AnalysisDriver.SucceedAsync(before, render, "overlay-video", overlayContent);
            await club.WaitForStageAsync(completed, "completed");
            completedArtifacts = await ReadCompletedArtifactsAsync(club.Coach);

            failed = await club.RequestAsync();
            await club.FailAsync(await club.WaitForJobAsync(failed, "detection"), 3);
            await club.WaitForStageAsync(failed, "failed");

            var otherMatch = await MediaSeed.MatchAsync(before, club.TeamId, coach.Id, "Away game");
            var otherVideo = await MediaSeed.AcceptedVideoAsync(before, otherMatch, coach.Id, overlayContent);
            using var request = await club.Coach.SendAsync(HttpMethod.Post, $"/videos/{otherVideo.Id}/analyses");
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
            withdrawn = (await ManagementSession.JsonAsync(request)).GetProperty("analysisId").GetGuid();
            await StartRenderAsync(withdrawn);
            await club.WaitForJobAsync(withdrawn, "render");
            using var archived = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{otherMatch}/archive");
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
            Assert.Equal("withdrawn", await club.StageAsync(withdrawn));

            renderingBefore = await AnalysisResultsAsync(before, rendering);
            failedBefore = await AnalysisResultsAsync(before, failed);
            withdrawnBefore = await AnalysisResultsAsync(before, withdrawn);

            async Task StartRenderAsync(Guid analysisId)
            {
                var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(analysisId, "detection"));
                await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            }
        }

        await using var after = Restart(dependencies);
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var clock = Stopwatch.StartNew();
        using var coachClient = await ClientSession.SignInAsync(after, coach);

        Assert.Equal("waiting", await StageAsync(after, waiting));
        Assert.Equal("detecting", await StageAsync(after, claimed));
        Assert.Equal("detecting", await StageAsync(after, stale));
        Assert.Equal("completed", await StageAsync(after, completed));
        Assert.Equal("rendering", await StageAsync(after, rendering));
        Assert.Equal(renderingBefore, await AnalysisResultsAsync(after, rendering));
        Assert.Equal(failedBefore, await AnalysisResultsAsync(after, failed));
        Assert.Equal(withdrawnBefore, await AnalysisResultsAsync(after, withdrawn));
        Assert.Equal(completedArtifacts, await ReadCompletedArtifactsAsync(coachClient));

        // Managers holding either kind of claim can report after the restart.
        await AnalysisDriver.SucceedAsync(after, claimedCredential, "detection-results", _detections);
        await AnalysisDriver.SucceedAsync(after, rendererCredential, "overlay-video", overlayContent);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, claimed) == "rendering");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, rendering) == "completed");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The workflow resumed after {clock.Elapsed}.");
        Assert.Equal(1L, await RenderJobsAsync(after, claimed));
        Assert.Equal(1L, await RenderJobsAsync(after, rendering));
        var resumedOverlayId = await Seed.QueryAsync<Guid>(after,
            "SELECT id FROM app.artifact WHERE analysis_id = @rendering AND kind = 'overlay-video'", new { rendering });
        using var resumedOverlay = await coachClient.GetAsync($"/artifacts/{resumedOverlayId}");
        Assert.Equal(HttpStatusCode.OK, resumedOverlay.StatusCode);
        Assert.Equal(overlayContent, await resumedOverlay.Content.ReadAsByteArrayAsync(ct));

        // The Manager that never returns loses its claim under the normal 5-minute rule.
        after.Time.Advance(TimeSpan.FromMinutes(5));
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob }) == "available");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "waiting");
        await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(after, failed) == WorkflowStatus.Complete);
        await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(after, withdrawn) == WorkflowStatus.Complete);
        Assert.Equal(failedBefore, await AnalysisResultsAsync(after, failed));
        Assert.Equal(withdrawnBefore, await AnalysisResultsAsync(after, withdrawn));

        async Task<(Guid Detections, Guid Overlay)> ReadCompletedArtifactsAsync(ClientSession session)
        {
            using var analysis = await session.GetAsync($"/analyses/{completed}");
            Assert.Equal(HttpStatusCode.OK, analysis.StatusCode);
            var artifacts = (await ManagementSession.JsonAsync(analysis)).GetProperty("artifacts");
            Assert.Equal(2, artifacts.GetArrayLength());

            var detections = await ReadArtifactAsync("detection-results", "application/json", _detections);
            var overlay = await ReadArtifactAsync("overlay-video", "video/mp4", overlayContent);
            return (detections, overlay);

            async Task<Guid> ReadArtifactAsync(string kind, string contentType, byte[] expected)
            {
                var artifact = Assert.Single(artifacts.EnumerateArray(), item => item.GetProperty("kind").GetString() == kind);
                var id = artifact.GetProperty("id").GetGuid();
                using var response = await session.Client.GetAsync(
                    $"{ClientSession.Prefix}/artifacts/{id}", HttpCompletionOption.ResponseHeadersRead, ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
                Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync(ct));
                return id;
            }
        }
    }

    [Fact]
    public async Task An_outcome_reported_around_a_restart_advances_its_workflow_once()
    {
        Guid analysisId, jobId, attemptId, uploadId, unstarted;
        string credential;
        PlatformDependencies dependencies;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            jobId = await club.WaitForJobAsync(analysisId, "detection");
            (attemptId, credential) = await club.Manager.ClaimAsync(jobId);
            using var attempt = StaffSession.For(before, credential);
            uploadId = await attempt.UploadArtifactAsync("detection-results", _detections);

            // The Platform stops after storing the outcome but before announcing it to the workflow.
            await Seed.ExecuteAsync(
                before,
                """
                UPDATE app.job_attempt SET ended_at = @now, result = 'succeeded',
                    outcome_payload = jsonb_build_object('result', 'succeeded', 'artifactUploadIds', jsonb_build_array(@uploadId),
                        'resourceNeedsUnmet', false, 'reportedAt', @now)
                WHERE id = @attemptId;
                UPDATE app.job SET state = 'succeeded', version = version + 1 WHERE id = @jobId;
                """,
                new { attemptId, jobId, uploadId, now = PlatformFactory.Start });

            // And it stops after storing a request but before starting its workflow.
            unstarted = Guid.NewGuid();
            await Seed.ExecuteAsync(
                before,
                "INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at) VALUES (@unstarted, @VideoId, @Id, 'waiting', @now, @now)",
                new { unstarted, club.VideoId, club.CoachMember.Id, now = PlatformFactory.Start });
        }

        await using var after = Restart(dependencies);

        await AnalysisDriver.WaitForAsync(async () =>
            await CheckpointJobAsync(after, analysisId) is Guid currentJob && currentJob != jobId);
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job WHERE analysis_id = @unstarted AND kind = 'detection'", new { unstarted }) == 1);

        // Reporting the same outcome again after the restart changes nothing.
        using var job = StaffSession.For(after, credential);
        using var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());

        // Run a full pass with fresh scan cursors, independently of the hosted timer.
        using var reconciler = ActivatorUtilities.CreateInstance<StartupReconciler>(after.Services);
        Assert.Equal((0, 0), await reconciler.ReconcileAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal(1L, await Seed.QueryAsync<long>(after,
            "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'detection-results'", new { analysisId }));
        Assert.Equal("rendering", await StageAsync(after, analysisId));
        Assert.NotNull(await Seed.QueryAsync<string?>(after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @unstarted", new { unstarted }));
    }

    [Fact]
    public async Task A_saved_render_outcome_is_replayed_even_when_creation_times_are_out_of_order()
    {
        byte[] content = [0, 0, 0, 24, 102, 116, 121, 112];
        Guid analysisId, attemptId, uploadId;
        string credential;
        PlatformDependencies dependencies;
        SeededMember coach;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;
            analysisId = await club.RequestAsync();
            var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(analysisId, "detection"));
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            var renderJob = await club.WaitForJobAsync(analysisId, "render");
            (attemptId, credential) = await club.Manager.ClaimAsync(renderJob);
            using var job = StaffSession.For(before, credential);
            uploadId = await job.UploadArtifactAsync("overlay-video", content);

            // Model a clock adjustment and a stop between committing the outcome and publishing its event.
            await Seed.ExecuteAsync(
                before,
                """
                UPDATE app.job SET state = 'succeeded', version = version + 1, created_at = @now - interval '1 second'
                WHERE id = @renderJob;
                UPDATE app.job_attempt SET ended_at = @now, result = 'succeeded',
                    outcome_payload = jsonb_build_object('result', 'succeeded', 'artifactUploadIds', jsonb_build_array(@uploadId),
                        'resourceNeedsUnmet', false, 'reportedAt', @now)
                WHERE id = @attemptId;
                """,
                new { renderJob, attemptId, uploadId, now = PlatformFactory.Start });
        }

        await using var after = Restart(dependencies);
        using var client = after.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var clock = Stopwatch.StartNew();
        using var retry = StaffSession.For(after, credential);
        using var repeated = await retry.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, analysisId) == "completed");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The workflow resumed after {clock.Elapsed}.");
        var artifactId = await Seed.QueryAsync<Guid>(
            after, "SELECT id FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'overlay-video'", new { analysisId });
        using var coachClient = await ClientSession.SignInAsync(after, coach);
        using var overlay = await coachClient.GetAsync($"/artifacts/{artifactId}");
        Assert.Equal(HttpStatusCode.OK, overlay.StatusCode);
        Assert.Equal(content, await overlay.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task Startup_workers_process_work_that_became_due_while_the_platform_was_stopped()
    {
        const string recipient = "restart@example.org";
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new SmtpCaptureServer();
        PlatformDependencies dependencies;
        Guid staleJob, uploadId;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore, smtp.Port))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            staleJob = await club.WaitForJobAsync(await club.RequestAsync(), "detection");
            await club.Manager.ClaimAsync(staleJob);
            using var upload = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/videos/uploads",
                new { fileName = "abandoned.mkv", sizeBytes = 10L, contentType = "video/x-matroska" });
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
            uploadId = (await ManagementSession.JsonAsync(upload)).GetProperty("uploadId").GetGuid();

            var database = before.Services.GetRequiredService<PlatformDatabase>();
            var outbox = before.Services.GetRequiredService<EmailOutbox>();
            await database.WriteAsync(s => outbox.EnqueueAsync(s, EmailTemplate.Invitation, recipient,
                new Dictionary<string, string?> { ["displayName"] = "Test Coach", ["token"] = "test-token" }, ct), ct);
            await Seed.ExecuteAsync(before, "DELETE FROM app.initialization WHERE singleton");
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Email:DispatcherEnabled"] = "true" });
        // Advance before starting the host, so no periodic timer can trigger a sweep.
        after.Time.Advance(TimeSpan.FromHours(25));
        using var client = after.CreateClient();
        using var notReady = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        Assert.Equal("claimed", await JobStateAsync());
        Assert.Equal("open", await UploadStatusAsync());
        Assert.Equal("queued", await EmailStatusAsync());
        Assert.Empty(smtp.Messages);

        await Seed.ExecuteAsync(after, "INSERT INTO app.initialization (singleton, version) VALUES (true, @version)",
            new { version = MigrationRunner.LatestVersion });
        await AnalysisDriver.WaitForAsync(async () => await JobStateAsync() == "available");
        await AnalysisDriver.WaitForAsync(async () => await UploadStatusAsync() == "aborted");
        await AnalysisDriver.WaitForAsync(async () => await EmailStatusAsync() == "sent");
        Assert.Equal(recipient, Assert.Single(smtp.Messages).To.Mailboxes.Single().Address);

        Task<string> JobStateAsync() =>
            Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob });

        Task<string> UploadStatusAsync() =>
            Seed.QueryAsync<string>(after, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId });

        Task<string> EmailStatusAsync() =>
            Seed.QueryAsync<string>(after, "SELECT status FROM app.email_delivery WHERE recipient = @recipient", new { recipient });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_drains_a_multi_batch_claim_backlog_without_waiting_for_maintenance_ticks(bool revoked)
    {
        const int backlog = 3 * ExpireStaleClaimsCommand.BatchSize + 25;
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?>
            {
                ["Herberger:Workflows:Enabled"] = "false",
                ["Herberger:Jobs:ExpirySweepEnabled"] = "false",
                ["Herberger:Jobs:MaintenanceEnabled"] = "false",
            }))
        {
            dependencies = before.Dependencies;
            var club = await StaffSeed.ClubAsync(before, [1, 2, 3]);
            var manager = await StaffSeed.ManagerAsync(before, club.Administrator.Id);
            await Seed.ExecuteAsync(before, """
                WITH analyses AS (
                    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
                    SELECT gen_random_uuid(), @VideoId, @CoachId, 'detecting', @now, @now FROM generate_series(1, @backlog)
                    RETURNING id
                ), jobs AS (
                    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, attempt_count, created_at)
                    SELECT gen_random_uuid(), id, 'detection', 1, 100, false, 'claimed',
                        CASE WHEN row_number() OVER (ORDER BY id) = 1 THEN 3 ELSE 1 END, @now FROM analyses
                    RETURNING id, attempt_count
                )
                INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at)
                SELECT gen_random_uuid(), id, attempt_count, @ManagerId, uuid_send(id), @now FROM jobs
                """, new { club.VideoId, CoachId = club.Coach.Id, ManagerId = manager.Id, backlog, now = before.Time.GetUtcNow() });

            if (revoked)
            {
                var coordinator = before.Services.GetRequiredService<JobCoordinator>();
                var database = before.Services.GetRequiredService<PlatformDatabase>();
                Assert.True(await database.WriteAsync(s => coordinator.RevokeManagerAsync(s, manager.Id, club.Administrator.Id, ct), ct));
            }
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        if (!revoked)
        {
            after.Time.Advance(TimeSpan.FromMinutes(5));
        }

        // The clock stays fixed after startup, so the timer cannot trigger a second sweep.
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var result = revoked ? "failed" : "expired";
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job_attempt WHERE result = @result", new { result }) == backlog);
        Assert.Equal(backlog - 1L, await Seed.QueryAsync<long>(after,
            "SELECT count(*) FROM app.job WHERE state = 'available' AND attempt_count = 1"));
        Assert.Equal(1L, await Seed.QueryAsync<long>(after,
            "SELECT count(*) FROM app.job WHERE state = 'failed' AND attempt_count = 3"));
    }

    [Fact]
    public async Task Startup_drains_both_reconciliation_backlogs_before_retrying_failed_items()
    {
        const int backlog = 102;
        var ct = TestContext.Current.CancellationToken;
        var noWorkflows = new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" };
        PlatformDependencies dependencies;
        Guid videoId, coachId, managerId;
        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            var club = await StaffSeed.ClubAsync(before, [0, 0, 0, 24, 102, 116, 121, 112]);
            (videoId, coachId) = (club.VideoId, club.Coach.Id);
            (managerId, _, _) = await StaffSeed.ManagerAsync(before, club.Administrator.Id);
            var requests = before.Services.GetRequiredService<AnalysisRequests>();
            var stamp = await Seed.QueryAsync<string>(before, "SELECT security_stamp FROM app.member WHERE id = @coachId", new { coachId });
            for (var i = 0; i < backlog; i++)
            {
                var (analysisId, _) = await requests.RequestAsync(videoId, coachId, stamp, ct);
                Assert.NotNull(analysisId);
            }

            await AnalysisDriver.WaitForAsync(async () => await Seed.QueryAsync<long>(before, """
                SELECT count(*) FROM wfc."Workflow" WHERE "WorkflowDefinitionId" = 'analysis'
                  AND ("Data"::jsonb->>'JobId')::uuid <> '00000000-0000-0000-0000-000000000000'
                """) == backlog);
        }

        await using (var offline = new PlatformFactory(dependencies, noWorkflows))
        {
            // Commit the outcomes without publishing them, and persist another backlog without submitting it.
            await Seed.ExecuteAsync(offline, """
                UPDATE app.job SET state = 'failed', attempt_count = 3, version = version + 1;
                INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
                SELECT gen_random_uuid(), id, 3, @managerId, uuid_send(id), @now, @now, 'failed' FROM app.job;
                INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
                SELECT ('00000000-0000-0000-0000-' || lpad(n::text, 12, '0'))::uuid, @videoId, @coachId, 'waiting', @now, @now
                FROM generate_series(1, @backlog) n;
                ALTER TABLE wfc."Workflow" ADD CONSTRAINT test_block_first_analysis
                    CHECK ("Reference" <> '00000000000000000000000000000001') NOT VALID;
                """, new { videoId, coachId, managerId, backlog, now = PlatformFactory.Start });
            var firstJob = await Seed.QueryAsync<Guid>(offline, "SELECT id FROM app.job ORDER BY id LIMIT 1");
            await Seed.ExecuteAsync(offline, $"""
                ALTER TABLE wfc."Event" ADD CONSTRAINT test_block_first_outcome
                    CHECK ("EventName" <> 'job-attempt-ended' OR "EventKey" <> '{firstJob:N}') NOT VALID;
                """);
        }

        await using var after = new PlatformFactory(dependencies);
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        // The clock stays fixed: both scans must move past their first failed item and drain all later pages.
        await AnalysisDriver.WaitForAsync(async () => await UnstartedAsync() == 1 && await FailedAsync() == backlog - 1);
        await Seed.ExecuteAsync(after, """
            ALTER TABLE wfc."Workflow" DROP CONSTRAINT test_block_first_analysis;
            ALTER TABLE wfc."Event" DROP CONSTRAINT test_block_first_outcome;
            """);
        await AdvanceReconciliationUntilAsync(after, async () => await UnstartedAsync() == 0 && await FailedAsync() == backlog);
        await AnalysisDriver.WaitForAsync(async () => await Seed.QueryAsync<long>(after, """
            SELECT count(*) FROM app.job WHERE kind = 'detection' AND state = 'available'
            """) == backlog);
        Assert.Equal(2L * backlog, await Seed.QueryAsync<long>(after, """
            SELECT count(*) FROM wfc."Workflow" WHERE "WorkflowDefinitionId" = 'analysis'
            """));
        Assert.Equal(backlog, await Seed.QueryAsync<long>(after, """
            SELECT count(*) FROM app.email_delivery WHERE template = 'analysis-failed'
            """));

        Task<long> UnstartedAsync() => Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.analysis WHERE workflow_instance_id IS NULL");

        Task<long> FailedAsync() => Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.analysis WHERE stage = 'failed'");
    }

    private static Task AdvanceReconciliationUntilAsync(PlatformFactory factory, Func<Task<bool>> condition) =>
        AnalysisDriver.WaitForAsync(async () =>
        {
            if (await condition())
            {
                return true;
            }

            factory.Time.Advance(TimeSpan.FromSeconds(5));
            return false;
        });

    private static PlatformFactory Restart(PlatformDependencies dependencies) =>
        new(dependencies, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "true" });

    private static Task<string> StageAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private static Task<long> RenderJobsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId });

    private static Task<string> AnalysisResultsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, """
            SELECT jsonb_build_object('stage', a.stage, 'failure', a.failure_reason,
                'jobs', (SELECT jsonb_agg(jsonb_build_array(id, kind, state, attempt_count) ORDER BY id)
                         FROM app.job WHERE analysis_id = a.id),
                'artifacts', (SELECT jsonb_agg(jsonb_build_array(id, kind) ORDER BY id)
                              FROM app.artifact WHERE analysis_id = a.id))::text
            FROM app.analysis a WHERE a.id = @analysisId
            """, new { analysisId });

    private static Task<Guid?> CheckpointJobAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<Guid?>(factory, """
            SELECT (w."Data"::jsonb->>'JobId')::uuid
            FROM app.analysis a LEFT JOIN wfc."Workflow" w ON w."InstanceId"::text = a.workflow_instance_id
            WHERE a.id = @analysisId
            """, new { analysisId });

    private static Task BlockOutcomeEventsAsync(PlatformFactory factory) => Seed.ExecuteAsync(factory, """
        ALTER TABLE wfc."Event" ADD CONSTRAINT test_stop_outcomes CHECK ("EventName" <> 'job-attempt-ended') NOT VALID
        """);

    private static Task AllowOutcomeEventsAsync(PlatformFactory factory) =>
        Seed.ExecuteAsync(factory, """ALTER TABLE wfc."Event" DROP CONSTRAINT test_stop_outcomes""");

    private sealed class StartupProbe(Action start, Action stop) : IBackgroundTask
    {
        public void Start() => start();

        public void Stop() => stop();
    }
}
