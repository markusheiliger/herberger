using System.Diagnostics;
using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Processing.Recovery;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task The_workflow_engine_shuts_down_cleanly_after_repeated_stop_requests()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        await club.WaitForJobAsync(analysisId, "detection");

        var reconciler = factory.Services.GetRequiredService<StartupReconciler>();
        await reconciler.StopAsync(TestContext.Current.CancellationToken);
        // Factory disposal asks the hosted service to stop again.
    }

    [Fact]
    public async Task Analyses_keep_their_stage_and_results_and_continue_after_a_restart()
    {
        Guid waiting, claimed, rendering, completed, failed, withdrawn, stale;
        Guid staleJob, detectionId, overlayId, overlayUpload, renderingDetectionId;
        string claimedCredential, heldRenderCredential, renderCredential;
        PlatformDependencies dependencies;
        SeededMember coach;
        Dictionary<Guid, string> snapshots = [];

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;

            waiting = await club.RequestAsync();
            await club.WaitForJobAsync(waiting, "detection");

            claimed = await club.RequestAsync();
            var claimedJob = await club.WaitForJobAsync(claimed, "detection");
            (_, claimedCredential) = await club.Manager.ClaimAsync(claimedJob);

            stale = await club.RequestAsync();
            staleJob = await club.WaitForJobAsync(stale, "detection");
            var (staleAttempt, _) = await club.Manager.ClaimAsync(staleJob);
            // This claim crosses the five-minute limit while the host is stopped.
            await Seed.ExecuteAsync(before, "UPDATE app.job_attempt SET claimed_at = @claimedAt WHERE id = @staleAttempt",
                new { staleAttempt, claimedAt = PlatformFactory.Start.AddMinutes(-4) });

            rendering = await club.RequestAsync();
            var (_, renderingDetection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(rendering, "detection"));
            await AnalysisDriver.SucceedAsync(before, renderingDetection, "detection-results", _detections);
            (_, heldRenderCredential) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(rendering, "render"));
            renderingDetectionId = await ArtifactIdAsync(before, rendering, "detection-results");

            completed = await club.RequestAsync();
            var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "detection"));
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            (_, renderCredential) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "render"));
            using var render = StaffSession.For(before, renderCredential);
            overlayUpload = await render.UploadArtifactAsync("overlay-video", _overlay);
            using var outcome = await render.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { overlayUpload } });
            Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
            await club.WaitForStageAsync(completed, "completed");
            detectionId = await ArtifactIdAsync(before, completed, "detection-results");
            overlayId = await ArtifactIdAsync(before, completed, "overlay-video");

            failed = await club.RequestAsync();
            await club.FailAsync(await club.WaitForJobAsync(failed, "detection"), 3);

            var separateVideo = await MediaSeed.AcceptedVideoAsync(before, club.MatchId, coach.Id, _overlay);
            using var request = await club.Coach.SendAsync(HttpMethod.Post, $"/videos/{separateVideo.Id}/analyses");
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
            withdrawn = (await ManagementSession.JsonAsync(request)).GetProperty("analysisId").GetGuid();
            var withdrawnJob = await club.WaitForJobAsync(withdrawn, "detection");
            await club.Manager.ClaimAsync(withdrawnJob);
            using var administrator = await ManagementSession.SignInAsync(before, club.Administrator);
            using var withdrawal = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{separateVideo.Id}", ifMatch: 1);
            Assert.Equal(HttpStatusCode.Accepted, withdrawal.StatusCode);

            foreach (var (id, stage) in new[]
            {
                (waiting, "waiting"), (claimed, "detecting"), (rendering, "rendering"),
                (completed, "completed"), (failed, "failed"), (withdrawn, "withdrawn"),
            })
            {
                await club.WaitForStageAsync(id, stage);
                snapshots.Add(id, await SnapshotAsync(before, id));
            }

            foreach (var id in new[] { completed, failed, withdrawn })
            {
                await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(before, id) == WorkflowStatus.Complete);
            }
        }

        await using var after = Restart(dependencies);
        after.Time.Advance(TimeSpan.FromMinutes(1));
        await after.Services.GetRequiredService<PlatformReadiness>().WhenReadyAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        using var coachClient = await ClientSession.SignInAsync(after, coach);

        foreach (var (id, snapshot) in snapshots)
        {
            Assert.Equal(snapshot, await SnapshotAsync(after, id));
        }

        using var renderAfter = StaffSession.For(after, renderCredential);
        using var repeated = await renderAfter.SendAsync(
            HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { overlayUpload } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        await VerifyArtifactAsync(coachClient, detectionId, _detections, "application/json");
        await VerifyArtifactAsync(coachClient, overlayId, _overlay, "video/mp4");
        await VerifyArtifactAsync(coachClient, renderingDetectionId, _detections, "application/json");

        await AnalysisDriver.SucceedAsync(after, heldRenderCredential, "overlay-video", _overlay);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, rendering) == "completed");
        Assert.Equal(1L, await RenderJobsAsync(after, rendering));
        Assert.Equal(renderingDetectionId, await ArtifactIdAsync(after, rendering, "detection-results"));
        await VerifyArtifactAsync(coachClient, await ArtifactIdAsync(after, rendering, "overlay-video"), _overlay, "video/mp4");

        // The Manager that held the claim reports after the restart; the workflow continues.
        await AnalysisDriver.SucceedAsync(after, claimedCredential, "detection-results", _detections);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, claimed) == "rendering");
        Assert.Equal(1L, await RenderJobsAsync(after, claimed));

        // The startup sweep handles the expired claim without waiting for a timer tick.
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob }) == "available");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "waiting");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"Workflows resumed after {clock.Elapsed}.");

        foreach (var id in new[] { completed, failed, withdrawn })
        {
            Assert.Equal(WorkflowStatus.Complete, await AnalysisDriver.WorkflowStatusAsync(after, id));
            Assert.Equal(snapshots[id], await SnapshotAsync(after, id));
        }
    }

    [Fact]
    public async Task An_outcome_reported_around_a_restart_advances_its_workflow_once()
    {
        Guid analysisId, jobId, attemptId, unstarted;
        string credential;
        PlatformDependencies dependencies;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            jobId = await club.WaitForJobAsync(analysisId, "detection");
            (attemptId, credential) = await club.Manager.ClaimAsync(jobId);

            // The Platform stops after storing the outcome but before announcing it to the workflow.
            await Seed.ExecuteAsync(
                before,
                """
                UPDATE app.job_attempt SET ended_at = @now, result = 'succeeded',
                    outcome_payload = '{"result":"succeeded","artifactUploadIds":[],"resourceNeedsUnmet":false,"reportedAt":"2026-12-21T09:00:00Z"}'
                WHERE id = @attemptId;
                UPDATE app.job SET state = 'succeeded', version = version + 1 WHERE id = @jobId;
                """,
                new { attemptId, jobId, now = PlatformFactory.Start });

            // And it stops after storing a request but before starting its workflow.
            unstarted = Guid.NewGuid();
            await Seed.ExecuteAsync(
                before,
                "INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at) VALUES (@unstarted, @VideoId, @Id, 'waiting', @now, @now)",
                new { unstarted, club.VideoId, club.CoachMember.Id, now = PlatformFactory.Start });
        }

        await using var after = Restart(dependencies);

        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, analysisId) == "rendering");
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job WHERE analysis_id = @unstarted AND kind = 'detection'", new { unstarted }) == 1);

        // Reporting the same outcome again after the restart changes nothing.
        using var job = StaffSession.For(after, credential);
        var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal("rendering", await StageAsync(after, analysisId));
        Assert.NotNull(await Seed.QueryAsync<string?>(after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @unstarted", new { unstarted }));
    }

    [Fact]
    public async Task Recovery_republishes_the_render_outcome_even_if_its_job_timestamp_is_older()
    {
        Guid analysisId;
        PlatformDependencies dependencies;
        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            var detectionJob = await club.WaitForJobAsync(analysisId, "detection");
            var (_, detection) = await club.Manager.ClaimAsync(detectionJob);
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            var renderJob = await club.WaitForJobAsync(analysisId, "render");
            var (attemptId, _) = await club.Manager.ClaimAsync(renderJob);

            // A clock adjustment can make the later step's timestamp earlier. The render outcome
            // is durable but has not yet been announced to Workflow Core.
            await Seed.ExecuteAsync(before, """
                UPDATE app.job_attempt SET ended_at = @now, result = 'failed', failure_reason = 'Render failed.'
                WHERE id = @attemptId;
                UPDATE app.job SET state = 'failed', version = version + 1, failure_reason = 'Render failed.', created_at = @earlier
                WHERE id = @renderJob;
                """, new { attemptId, renderJob, now = PlatformFactory.Start, earlier = PlatformFactory.Start.AddSeconds(-1) });
        }

        await using var after = Restart(dependencies);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, analysisId) == "failed");
    }

    private static PlatformFactory Restart(PlatformDependencies dependencies) =>
        new(dependencies, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "true" });

    private static Task<string> StageAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private static Task<long> RenderJobsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId });

    private static Task<Guid> ArtifactIdAsync(PlatformFactory factory, Guid analysisId, string kind) =>
        Seed.QueryAsync<Guid>(factory, "SELECT id FROM app.artifact WHERE analysis_id = @analysisId AND kind = @kind", new { analysisId, kind });

    private static Task<string> SnapshotAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, """
            SELECT jsonb_build_object(
                'stage', stage, 'createdAt', created_at, 'changedAt', stage_changed_at,
                'reason', failure_reason, 'workflow', workflow_instance_id,
                'jobs', (SELECT jsonb_agg(to_jsonb(j) ORDER BY j.id) FROM app.job j WHERE j.analysis_id = a.id),
                'artifacts', (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.id) FROM app.artifact r WHERE r.analysis_id = a.id)
            )::text
            FROM app.analysis a WHERE id = @analysisId
            """, new { analysisId });

    private static async Task VerifyArtifactAsync(ClientSession client, Guid artifactId, byte[] bytes, string contentType)
    {
        using var response = await client.GetAsync($"/artifacts/{artifactId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }
}
