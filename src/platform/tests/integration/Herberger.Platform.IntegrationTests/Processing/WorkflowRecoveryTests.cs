using System.Diagnostics;
using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.IntegrationTests.Infrastructure;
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
    public async Task Repeated_shutdown_of_running_workflows_is_safe()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await club.WaitForJobAsync(await club.RequestAsync(), "detection");

        var reconciler = factory.Services.GetRequiredService<StartupReconciler>();
        var cancellation = TestContext.Current.CancellationToken;
        await reconciler.StopAsync(cancellation);
        await reconciler.StopAsync(cancellation);
        Assert.NotNull(reconciler.ExecuteTask);
        await reconciler.ExecuteTask.WaitAsync(cancellation);
    }

    [Fact]
    public async Task Analyses_keep_their_stage_and_results_and_continue_after_a_restart()
    {
        Guid waiting, claimed, rendering, completed, failed, withdrawn, stale;
        Guid waitingJob, staleJob, withdrawnAttempt;
        Guid[] completedArtifacts;
        string claimedCredential, renderCredential, managerSecret;
        PlatformDependencies dependencies;
        SeededMember coach, administrator;
        Dictionary<Guid, (string? Stage, DateTimeOffset Changed, string? Reason)> stages;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            coach = club.CoachMember;
            administrator = club.Administrator;
            managerSecret = (await StaffSeed.ManagerAsync(before, administrator.Id)).Secret;

            waiting = await club.RequestAsync();
            waitingJob = await club.WaitForJobAsync(waiting, "detection");

            claimed = await club.RequestAsync();
            (_, claimedCredential) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(claimed, "detection"));

            stale = await club.RequestAsync();
            staleJob = await club.WaitForJobAsync(stale, "detection");
            await club.Manager.ClaimAsync(staleJob);

            rendering = await club.RequestAsync();
            var (_, renderingDetection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(rendering, "detection"));
            await AnalysisDriver.SucceedAsync(before, renderingDetection, "detection-results", _detections);
            (_, renderCredential) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(rendering, "render"));

            completed = await club.RequestAsync();
            var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "detection"));
            await AnalysisDriver.SucceedAsync(before, detection, "detection-results", _detections);
            var (_, render) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(completed, "render"));
            await AnalysisDriver.SucceedAsync(before, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
            await club.WaitForStageAsync(completed, "completed");
            completedArtifacts = await Seed.QueryAsync<Guid[]>(
                before, "SELECT array_agg(id ORDER BY kind) FROM app.artifact WHERE analysis_id = @completed", new { completed });
            Assert.Equal(2, completedArtifacts.Length);

            failed = await club.RequestAsync();
            await club.FailAsync(await club.WaitForJobAsync(failed, "detection"), 3);
            await club.WaitForStageAsync(failed, "failed");

            var archivedMatch = await MediaSeed.MatchAsync(before, club.TeamId, coach.Id, "Withdrawn match");
            var archivedVideo = await MediaSeed.AcceptedVideoAsync(before, archivedMatch, coach.Id, [1, 2]);
            using var request = await club.Coach.SendAsync(HttpMethod.Post, $"/videos/{archivedVideo.Id}/analyses");
            Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
            withdrawn = (await ManagementSession.JsonAsync(request)).GetProperty("analysisId").GetGuid();
            (withdrawnAttempt, _) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(withdrawn, "detection"));
            using var archived = await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{archivedMatch}/archive", ifMatch: 1);
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
            foreach (var terminal in new[] { completed, failed, withdrawn })
            {
                await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(before, terminal) == WorkflowStatus.Complete);
            }

            using var management = await ManagementSession.SignInAsync(before, administrator);
            stages = new Dictionary<Guid, (string?, DateTimeOffset, string?)>();
            foreach (var (id, stage) in new[]
            {
                (waiting, "waiting"), (claimed, "detecting"), (stale, "detecting"), (rendering, "rendering"),
                (completed, "completed"), (failed, "failed"), (withdrawn, "withdrawn"),
            })
            {
                var snapshot = await ReadStageAsync(management, id);
                Assert.Equal(stage, snapshot.Stage);
                stages.Add(id, snapshot);
            }
            Assert.Equal(Analysis.DetectionFailedReason, stages[failed].Reason);
            Assert.Null(stages[withdrawn].Reason);
            Assert.Equal("the analysis was withdrawn", await WithdrawalReasonAsync(before, withdrawnAttempt));
        }

        await using var after = Restart(dependencies);
        using var client = after.CreateClient();
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var clock = Stopwatch.StartNew();
        using var coachClient = await ClientSession.SignInAsync(after, coach);
        using var managementAfter = await ManagementSession.SignInAsync(after, administrator);
        using var managerAfter = StaffSession.For(after, managerSecret);

        foreach (var (id, snapshot) in stages)
        {
            Assert.Equal(snapshot, await ReadStageAsync(managementAfter, id));
        }
        using var detections = await coachClient.GetAsync($"/artifacts/{completedArtifacts[0]}");
        using var overlay = await coachClient.GetAsync($"/artifacts/{completedArtifacts[1]}");
        Assert.Equal(HttpStatusCode.OK, detections.StatusCode);
        Assert.Equal(HttpStatusCode.OK, overlay.StatusCode);
        Assert.Equal(_detections, await detections.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("video/mp4", overlay.Content.Headers.ContentType?.MediaType);

        await managerAfter.ClaimAsync(waitingJob);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, waiting) == "detecting");

        // The Manager that held the claim reports after the restart; the workflow continues.
        await AnalysisDriver.SucceedAsync(after, claimedCredential, "detection-results", _detections);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, claimed) == "rendering");
        Assert.Equal(1L, await RenderJobsAsync(after, claimed));

        await AnalysisDriver.SucceedAsync(after, renderCredential, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, rendering) == "completed");

        // The Manager that never returns loses its claim under the normal 5-minute rule.
        after.Time.Advance(TimeSpan.FromMinutes(5));
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<string>(after, "SELECT state FROM app.job WHERE id = @staleJob", new { staleJob }) == "available");
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "waiting");
        await managerAfter.ClaimAsync(staleJob);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(after, stale) == "detecting");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The active workflows resumed after {clock.Elapsed}.");

        foreach (var terminal in new[] { completed, failed, withdrawn })
        {
            Assert.Equal(stages[terminal], await ReadStageAsync(managementAfter, terminal));
            Assert.Equal(WorkflowStatus.Complete, await AnalysisDriver.WorkflowStatusAsync(after, terminal));
        }
        Assert.Equal("the analysis was withdrawn", await WithdrawalReasonAsync(after, withdrawnAttempt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_outcome_reported_around_a_restart_advances_its_workflow_once(bool renderAlreadyCreated)
    {
        Guid analysisId, jobId, uploadId, unstarted;
        string credential;
        PlatformDependencies dependencies;

        await using (var before = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            analysisId = await club.RequestAsync();
            jobId = await club.WaitForJobAsync(analysisId, "detection");
            (_, credential) = await club.Manager.ClaimAsync(jobId);
            using var job = StaffSession.For(before, credential);
            uploadId = await job.UploadArtifactAsync("detection-results", _detections);

            var instanceId = await Seed.QueryAsync<string>(
                before, "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId });
            var persistence = before.Services.GetRequiredService<IPersistenceProvider>();
            var cancellation = TestContext.Current.CancellationToken;
            await AnalysisDriver.WaitForAsync(async () =>
                (await persistence.GetWorkflowInstance(instanceId, cancellation)).NextExecution is null);
            await before.Services.GetRequiredService<StartupReconciler>().StopAsync(cancellation);
            using var reported = await job.SendAsync(
                HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
            Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
            Assert.Equal("detecting", await StageAsync(before, analysisId));

            // Model a crash between the application transaction and the Workflow Core event write.
            await Seed.ExecuteAsync(
                before, """DELETE FROM wfc."Event" WHERE "EventKey" = @key""", new { key = jobId.ToString("N") });

            if (renderAlreadyCreated)
            {
                // The application committed the detection step, but the workflow checkpoint still waits on detection.
                await Seed.ExecuteAsync(
                    before,
                    """
                    UPDATE app.analysis SET stage = 'rendering' WHERE id = @analysisId;
                    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
                    VALUES (@renderId, @analysisId, 'render', 2, 4096, false, 'available', @now);
                    """,
                    new { analysisId, renderId = Guid.NewGuid(), now = PlatformFactory.Start.AddSeconds(1) });
            }

            // And it stops after storing a request but before starting its workflow.
            unstarted = Guid.NewGuid();
            await Seed.ExecuteAsync(
                before,
                "INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at) VALUES (@unstarted, @VideoId, @Id, 'waiting', @now, @now)",
                new { unstarted, club.VideoId, club.CoachMember.Id, now = PlatformFactory.Start });
        }

        await using var after = Restart(dependencies);

        var persisted = after.Services.GetRequiredService<IPersistenceProvider>();
        var workflowId = await Seed.QueryAsync<string>(
            after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId });
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var instance = await persisted.GetWorkflowInstance(workflowId, TestContext.Current.CancellationToken);
            return instance.Data is AnalysisData data && data.JobId != jobId && instance.NextExecution is null;
        });
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.job WHERE analysis_id = @unstarted AND kind = 'detection'", new { unstarted }) == 1);

        // Reporting the same outcome again after the restart changes nothing.
        using var restartedJob = StaffSession.For(after, credential);
        using var repeated = await restartedJob.SendAsync(
            HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(PlatformFactory.Start, (await ManagementSession.JsonAsync(repeated)).GetProperty("reportedAt").GetDateTimeOffset());
        Assert.Equal(1L, await RenderJobsAsync(after, analysisId));
        Assert.Equal(1L, await Seed.QueryAsync<long>(
            after, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'detection-results'", new { analysisId }));
        Assert.Equal("rendering", await StageAsync(after, analysisId));
        Assert.NotNull(await Seed.QueryAsync<string?>(after, "SELECT workflow_instance_id FROM app.analysis WHERE id = @unstarted", new { unstarted }));
    }

    private static PlatformFactory Restart(PlatformDependencies dependencies) =>
        new(dependencies, new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "true" });

    private static Task<string> StageAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    private static async Task<(string? Stage, DateTimeOffset Changed, string? Reason)> ReadStageAsync(ManagementSession session, Guid id)
    {
        using var response = await session.GetAsync($"/analyses/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var analysis = await ManagementSession.JsonAsync(response);
        return (analysis.GetProperty("stage").GetString(),
            analysis.GetProperty("stageChangedAt").GetDateTimeOffset(),
            analysis.TryGetProperty("failureReason", out var reason) ? reason.GetString() : null);
    }

    private static Task<string> WithdrawalReasonAsync(PlatformFactory factory, Guid attempt) =>
        Seed.QueryAsync<string>(factory, "SELECT failure_reason FROM app.job_attempt WHERE id = @attempt", new { attempt });

    private static Task<long> RenderJobsAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId });
}
