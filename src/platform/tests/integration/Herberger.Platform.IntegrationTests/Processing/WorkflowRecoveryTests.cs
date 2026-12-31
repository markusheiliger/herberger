using System.Diagnostics;
using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing.Recovery;
using Microsoft.Extensions.DependencyInjection;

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
        Guid waiting, claimed, completed, stale;
        Guid claimedJob, staleJob, detectionId, overlayId, overlayUpload;
        string claimedCredential;
        string renderCredential;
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
            var (staleAttempt, _) = await club.Manager.ClaimAsync(staleJob);
            // This claim crosses the five-minute limit while the host is stopped.
            await Seed.ExecuteAsync(before, "UPDATE app.job_attempt SET claimed_at = @claimedAt WHERE id = @staleAttempt",
                new { staleAttempt, claimedAt = PlatformFactory.Start.AddMinutes(-4) });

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
        }

        await using var after = Restart(dependencies);
        after.Time.Advance(TimeSpan.FromMinutes(1));
        var clock = Stopwatch.StartNew();
        using var coachClient = await ClientSession.SignInAsync(after, coach);

        Assert.Equal("waiting", await StageAsync(after, waiting));
        Assert.Equal("detecting", await StageAsync(after, claimed));
        Assert.Equal("completed", await StageAsync(after, completed));
        using var renderAfter = StaffSession.For(after, renderCredential);
        using var repeated = await renderAfter.SendAsync(
            HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { overlayUpload } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal(detectionId, await ArtifactIdAsync(after, completed, "detection-results"));
        Assert.Equal(overlayId, await ArtifactIdAsync(after, completed, "overlay-video"));
        using var detectionResult = await coachClient.GetAsync($"/artifacts/{detectionId}");
        Assert.Equal(HttpStatusCode.OK, detectionResult.StatusCode);
        Assert.Equal(_detections, await detectionResult.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var overlayResult = await coachClient.GetAsync($"/artifacts/{overlayId}");
        Assert.Equal(HttpStatusCode.OK, overlayResult.StatusCode);
        Assert.Equal("video/mp4", overlayResult.Content.Headers.ContentType?.MediaType);
        Assert.Equal(_overlay, await overlayResult.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        // The Manager that held the claim reports after the restart; the workflow continues.
        await AnalysisDriver.SucceedAsync(after, claimedCredential, "detection-results", _detections);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, claimed) == "rendering");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The workflow resumed after {clock.Elapsed}.");
        Assert.Equal(1L, await RenderJobsAsync(after, claimed));

        // The startup sweep handles the expired claim without waiting for a timer tick.
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob }) == "available");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "waiting");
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
}
