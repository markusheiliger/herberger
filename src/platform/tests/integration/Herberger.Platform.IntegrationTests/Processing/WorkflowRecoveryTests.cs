using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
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
    public async Task Analyses_keep_their_stage_and_results_and_continue_after_a_restart()
    {
        Guid waiting, claimed, completed, stale;
        Guid claimedJob, staleJob, overlayId;
        string claimedCredential;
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

            completed = await club.RequestAsync();
            var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "detection"));
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            var (_, render) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "render"));
            await AnalysisDriver.SucceedAsync(before, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
            await club.WaitForStageAsync(completed, "completed");
            overlayId = await Seed.QueryAsync<Guid>(
                before, "SELECT id FROM app.artifact WHERE analysis_id = @completed AND kind = 'overlay-video'", new { completed });
        }

        await using var after = Restart(dependencies);
        var clock = Stopwatch.StartNew();
        using var coachClient = await ClientSession.SignInAsync(after, coach);

        Assert.Equal("waiting", await StageAsync(after, waiting));
        Assert.Equal("detecting", await StageAsync(after, claimed));
        Assert.Equal("detecting", await StageAsync(after, stale));
        Assert.Equal("completed", await StageAsync(after, completed));
        var overlay = await coachClient.GetAsync($"/artifacts/{overlayId}");
        Assert.Equal(HttpStatusCode.OK, overlay.StatusCode);
        Assert.Equal("video/mp4", overlay.Content.Headers.ContentType?.MediaType);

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
    }

    [Fact]
    public async Task An_outcome_reported_around_a_restart_advances_its_workflow_once()
    {
        Guid analysisId, jobId, attemptId, unstarted;
        Guid uploadId;
        string credential;
        PlatformDependencies dependencies;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            jobId = await club.WaitForJobAsync(analysisId, "detection");
            (attemptId, credential) = await club.Manager.ClaimAsync(jobId);
            using var detection = StaffSession.For(before, credential);
            uploadId = await detection.UploadArtifactAsync("detection-results", _detections);
            var outcome = JsonSerializer.Serialize(new
            {
                result = "succeeded",
                artifactUploadIds = new[] { uploadId },
                resourceNeedsUnmet = false,
                reportedAt = PlatformFactory.Start,
            });

            // The Platform stops after storing the outcome but before announcing it to the workflow.
            await Seed.ExecuteAsync(
                before,
                """
                UPDATE app.job_attempt SET ended_at = @now, result = 'succeeded',
                    outcome_payload = CAST(@outcome AS jsonb)
                WHERE id = @attemptId;
                UPDATE app.job SET state = 'succeeded', version = version + 1 WHERE id = @jobId;
                """,
                new { attemptId, jobId, outcome, now = PlatformFactory.Start });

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
        var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal(1L, await Seed.QueryAsync<long>(
            after, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'detection-results'", new { analysisId }));
        Assert.Equal("rendering", await StageAsync(after, analysisId));
        Assert.NotNull(await Seed.QueryAsync<string?>(after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @unstarted", new { unstarted }));
    }

    [Fact]
    public async Task Failed_outcome_publication_is_retried_without_advancing_twice_or_restarting()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var detectionJob = await club.WaitForJobAsync(analysisId, "detection");
        var (_, credential) = await club.Manager.ClaimAsync(detectionJob);

        await BlockEventPublicationAsync(factory);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", _detections);
        Assert.Equal("succeeded", await JobStateAsync(factory, detectionJob));
        Assert.Equal("detecting", await club.StageAsync(analysisId));
        Assert.Equal(0L, await RenderJobsAsync(factory, analysisId));
        await RestoreEventPublicationAsync(factory);

        await WaitForRecoveryAsync(factory, async () => await RenderJobsAsync(factory, analysisId) == 1);
        var renderJob = await club.WaitForJobAsync(analysisId, "render");

        // A re-delivered detection wake must not settle the render job.
        await factory.Services.GetRequiredService<IWorkflowHost>().PublishEvent(
            JobCoordinator.AttemptEndedEvent, detectionJob.ToString("N"), new AttemptEndedData(Guid.Empty, "reconciled"));
        var (_, renderCredential) = await club.Manager.ClaimAsync(renderJob);
        await AnalysisDriver.SucceedAsync(factory, renderCredential, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
        await WaitForRecoveryAsync(factory, async () => await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete);

        Assert.Equal(1L, await RenderJobsAsync(factory, analysisId));
        Assert.Equal("completed", await club.StageAsync(analysisId));
        Assert.Equal(2L, await Seed.QueryAsync<long>(
            factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_analysis_start_recovers_without_restarting_or_creating_a_second_workflow(bool failRecording)
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var target = failRecording ? "app.analysis" : "wfc.\"Workflow\"";
        await Seed.ExecuteAsync(factory, """
            CREATE FUNCTION app.reject_analysis_start() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Test analysis start failure';
            END;
            $$;
            """);
        var operation = failRecording ? "UPDATE OF workflow_instance_id" : "INSERT";
        await Seed.ExecuteAsync(factory,
            $"CREATE TRIGGER reject_analysis_start BEFORE {operation} ON {target} FOR EACH ROW EXECUTE FUNCTION app.reject_analysis_start();");

        var analysisId = await club.RequestAsync();
        Assert.Null(await RecordedInstanceAsync(factory, analysisId));
        Assert.Equal(failRecording ? 1L : 0L, await AnalysisWorkflowCountAsync(factory, analysisId));

        await Seed.ExecuteAsync(factory, $"DROP TRIGGER reject_analysis_start ON {target};");
        await WaitForRecoveryAsync(factory, async () => await RecordedInstanceAsync(factory, analysisId) is not null);
        await club.WaitForJobAsync(analysisId, "detection");

        Assert.Equal(1L, await AnalysisWorkflowCountAsync(factory, analysisId));
    }

    [Fact]
    public async Task Concurrent_reconciliation_passes_schedule_only_one_workflow_per_request()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = Guid.NewGuid();
        await Seed.ExecuteAsync(
            factory,
            "INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at) VALUES (@analysisId, @VideoId, @Id, 'waiting', @now, @now)",
            new { analysisId, club.VideoId, club.CoachMember.Id, now = PlatformFactory.Start });

        var reconciler = factory.Services.GetRequiredService<StartupReconciler>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => reconciler.ReconcileAsync(TestContext.Current.CancellationToken)));

        Assert.NotNull(await RecordedInstanceAsync(factory, analysisId));
        await club.WaitForJobAsync(analysisId, "detection");
        Assert.Equal(1L, await AnalysisWorkflowCountAsync(factory, analysisId));
    }

    [Fact]
    public async Task Failed_withdrawal_publication_is_retried_without_restarting()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var detectionJob = await club.WaitForJobAsync(analysisId, "detection");
        await club.Manager.ClaimAsync(detectionJob);

        await BlockEventPublicationAsync(factory);
        using var response = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/archive");
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("withdrawn", await JobStateAsync(factory, detectionJob));
        Assert.Equal(WorkflowStatus.Runnable, await AnalysisDriver.WorkflowStatusAsync(factory, analysisId));
        await RestoreEventPublicationAsync(factory);

        await WaitForRecoveryAsync(factory, async () => await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete);
        Assert.Equal("withdrawn", await club.StageAsync(analysisId));
        Assert.Equal(0L, await RenderJobsAsync(factory, analysisId));
    }

    private static Task BlockEventPublicationAsync(PlatformFactory factory) => Seed.ExecuteAsync(factory, """
        CREATE FUNCTION wfc.reject_event() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Test event publication failure';
        END;
        $$;
        CREATE TRIGGER reject_event BEFORE INSERT ON wfc."Event" FOR EACH ROW EXECUTE FUNCTION wfc.reject_event();
        """);

    private static Task RestoreEventPublicationAsync(PlatformFactory factory) =>
        Seed.ExecuteAsync(factory, """DROP TRIGGER reject_event ON wfc."Event";""");

    private static Task WaitForRecoveryAsync(PlatformFactory factory, Func<Task<bool>> condition) =>
        AnalysisDriver.WaitForAsync(async () =>
        {
            factory.Time.Advance(StartupReconciler.RecoveryInterval);
            return await condition();
        });

    private static Task<string> JobStateAsync(PlatformFactory factory, Guid jobId) =>
        Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId });

    private static PlatformFactory Restart(PlatformDependencies dependencies) =>
        new(dependencies, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "true" });

    private static Task<string> StageAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private static Task<string?> RecordedInstanceAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string?>(factory, "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private static Task<long> AnalysisWorkflowCountAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(
            factory,
            """SELECT count(*) FROM wfc."Workflow" WHERE "WorkflowDefinitionId" = @name AND "Reference" = @reference""",
            new { name = AnalysisWorkflow.Name, reference = analysisId.ToString("N") });

    private static Task<long> RenderJobsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId });
}
