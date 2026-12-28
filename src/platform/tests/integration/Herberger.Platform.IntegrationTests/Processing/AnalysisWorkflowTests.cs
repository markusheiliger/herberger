using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// The analysis workflow end to end on embedded Workflow Core: request → detection → render → completed, final
/// failure, and withdrawal by archiving or deletion (User Story 4 scenarios 1–5; FR-026–FR-033).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class AnalysisWorkflowTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task A_request_runs_detection_then_render_and_completes_with_both_artifacts()
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();

        var detectionJob = await club.WaitForJobAsync(analysisId, "detection");
        var needs = await Seed.QueryAsync<(decimal Cpu, int Memory, bool Gpu)>(
            factory, "SELECT required_cpu_cores, required_memory_mib, requires_gpu FROM app.job WHERE id = @detectionJob", new { detectionJob });
        Assert.Equal((4m, 8192, false), needs);
        Assert.Equal("waiting", await club.StageAsync(analysisId));

        var (_, detection) = await club.Manager.ClaimAsync(detectionJob);
        Assert.Equal("detecting", await club.StageAsync(analysisId));
        await AnalysisDriver.SucceedAsync(factory, detection, "detection-results", Encoding.UTF8.GetBytes("""{"players":[]}"""));

        var renderJob = await club.WaitForJobAsync(analysisId, "render");
        var renderNeeds = await Seed.QueryAsync<(decimal Cpu, int Memory, bool Gpu)>(
            factory, "SELECT required_cpu_cores, required_memory_mib, requires_gpu FROM app.job WHERE id = @renderJob", new { renderJob });
        Assert.Equal((2m, 4096, false), renderNeeds);
        Assert.Equal("rendering", await club.StageAsync(analysisId));
        var (_, render) = await club.Manager.ClaimAsync(renderJob);
        await AnalysisDriver.SucceedAsync(factory, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);

        await club.WaitForStageAsync(analysisId, "completed");
        var analysis = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
        Assert.False(analysis.TryGetProperty("failureReason", out _));
        var kinds = analysis.GetProperty("artifacts").EnumerateArray().Select(a => a.GetProperty("kind").GetString()).Order(StringComparer.Ordinal);
        Assert.Equal(["detection-results", "overlay-video"], kinds);
        Assert.Equal(WorkflowStatus.Complete, await AnalysisDriver.WorkflowStatusAsync(factory, analysisId));
    }

    [Fact]
    public async Task Configured_resources_are_declared_on_new_jobs()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?>
            {
                ["Herberger:Jobs:Detection:CpuCores"] = "6.5",
                ["Herberger:Jobs:Detection:MemoryMib"] = "12288",
                ["Herberger:Jobs:Detection:RequiresGpu"] = "true",
            });
        using var club = await AnalysisDriver.ClubAsync(factory);
        var jobId = await club.WaitForJobAsync(await club.RequestAsync(), "detection");
        var needs = await Seed.QueryAsync<(decimal Cpu, int Memory, bool Gpu)>(
            factory, "SELECT required_cpu_cores, required_memory_mib, requires_gpu FROM app.job WHERE id = @jobId", new { jobId });
        Assert.Equal((6.5m, 12288, true), needs);
    }

    [Theory]
    [InlineData(false, Analysis.DetectionFailedReason)]
    [InlineData(true, "couldn't provide the resources")]
    public async Task A_final_job_failure_fails_the_analysis_with_a_user_safe_reason(bool resourceNeedsUnmet, string explanation)
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var jobId = await club.WaitForJobAsync(analysisId, "detection");

        await club.FailAsync(jobId, 2);
        Assert.Equal("waiting", await club.StageAsync(analysisId));
        var waiting = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
        Assert.Equal("waiting", waiting.GetProperty("stage").GetString());
        Assert.False(waiting.TryGetProperty("failureReason", out _));
        await club.FailAsync(jobId, 1, resourceNeedsUnmet);

        await club.WaitForStageAsync(analysisId, "failed");
        var analysis = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
        Assert.Contains(explanation, analysis.GetProperty("failureReason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("model crashed", analysis.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE kind = 'render'"));
    }

    [Theory]
    [InlineData("archive-match")]
    [InlineData("archive-team")]
    [InlineData("delete-video")]
    public async Task Archiving_or_deleting_withdraws_the_analysis_and_invalidates_open_credentials(string action)
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var jobId = await club.WaitForJobAsync(analysisId, "detection");
        var (_, credential) = await club.Manager.ClaimAsync(jobId);

        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var response = action switch
        {
            "archive-match" => await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/archive", ifMatch: 1),
            "archive-team" => await administrator.SendAsync(
                HttpMethod.Post,
                $"/teams/{club.TeamId}/archive",
                ifMatch: await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @TeamId", new { club.TeamId })),
            _ => await administrator.SendAsync(
                HttpMethod.Delete,
                $"/videos/{club.VideoId}",
                ifMatch: await Seed.QueryAsync<int>(factory, "SELECT version FROM app.video WHERE id = @VideoId", new { club.VideoId })),
        };
        Assert.True(response.IsSuccessStatusCode, $"{action} returned {response.StatusCode}.");

        Assert.Equal("withdrawn", await club.StageAsync(analysisId));
        Assert.Equal("withdrawn", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        using var job = StaffSession.For(factory, credential);
        Assert.Equal(HttpStatusCode.Unauthorized, (await job.GetAsync("/job")).StatusCode);
        await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete);
    }

    internal static Task<PlatformFactory> CreateAsync(PostgresFixture postgres, RustFsFixture objectStore) =>
        PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
}

/// <summary>A seeded club with a signed-in coach and a registered Staff Manager, and steps that drive analyses.</summary>
internal sealed class AnalysisDriver : IDisposable
{
    private AnalysisDriver(PlatformFactory factory) => Factory = factory;

    public PlatformFactory Factory { get; }

    public required SeededMember Administrator { get; init; }

    public required SeededMember CoachMember { get; init; }

    public required ClientSession Coach { get; init; }

    public required StaffSession Manager { get; init; }

    public required Guid TeamId { get; init; }

    public required Guid MatchId { get; init; }

    public required Guid VideoId { get; init; }

    public static async Task<AnalysisDriver> ClubAsync(PlatformFactory factory)
    {
        var club = await StaffSeed.ClubAsync(factory, [0, 0, 0, 24, 102, 116, 121, 112]);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        return new AnalysisDriver(factory)
        {
            Administrator = club.Administrator,
            CoachMember = club.Coach,
            Coach = await ClientSession.SignInAsync(factory, club.Coach),
            Manager = StaffSession.For(factory, registration.Secret),
            TeamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @MatchId", new { club.MatchId }),
            MatchId = club.MatchId,
            VideoId = club.VideoId,
        };
    }

    public async Task<Guid> RequestAsync()
    {
        var response = await Coach.SendAsync(HttpMethod.Post, $"/videos/{VideoId}/analyses");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await ManagementSession.JsonAsync(response)).GetProperty("analysisId").GetGuid();
    }

    public async Task<Guid> WaitForJobAsync(Guid analysisId, string kind)
    {
        Guid? jobId = null;
        await WaitForAsync(async () =>
        {
            jobId = await Seed.QueryAsync<Guid?>(
                Factory, "SELECT (SELECT id FROM app.job WHERE analysis_id = @analysisId AND kind = @kind)", new { analysisId, kind });
            return jobId is not null;
        });
        return jobId!.Value;
    }

    public Task<string> StageAsync(Guid analysisId) =>
        Seed.QueryAsync<string>(Factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId });

    public Task WaitForStageAsync(Guid analysisId, string stage) =>
        WaitForAsync(async () => await StageAsync(analysisId) == stage);

    /// <summary>Claims the job and reports a failed outcome, <paramref name="times"/> times.</summary>
    public async Task FailAsync(Guid jobId, int times, bool resourceNeedsUnmet = false)
    {
        for (var i = 0; i < times; i++)
        {
            var (_, credential) = await Manager.ClaimAsync(jobId);
            using var job = StaffSession.For(Factory, credential);
            Assert.Equal(HttpStatusCode.OK,
                (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", resourceNeedsUnmet })).StatusCode);
        }
    }

    public static async Task SucceedAsync(PlatformFactory factory, string credential, string kind, byte[] content)
    {
        using var job = StaffSession.For(factory, credential);
        var uploadId = await job.UploadArtifactAsync(kind, content);
        var outcome = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
    }

    public static async Task<WorkflowStatus?> WorkflowStatusAsync(PlatformFactory factory, Guid analysisId)
    {
        var instanceId = await Seed.QueryAsync<string?>(factory, "SELECT workflow_instance_id FROM app.analysis WHERE id = @analysisId", new { analysisId });
        if (instanceId is null)
        {
            return null;
        }

        var instance = await factory.Services.GetRequiredService<IPersistenceProvider>().GetWorkflowInstance(instanceId, TestContext.Current.CancellationToken);
        return instance.Status;
    }

    public static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition wasn't met in time.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    public void Dispose()
    {
        Coach.Dispose();
        Manager.Dispose();
    }
}
