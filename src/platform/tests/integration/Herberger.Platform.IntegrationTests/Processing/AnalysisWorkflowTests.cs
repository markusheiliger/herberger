using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Workflows;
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
        using var renderSession = StaffSession.For(factory, render);
        using var missing = await renderSession.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" });
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal("rendering", await club.StageAsync(analysisId));
        await AnalysisDriver.SucceedAsync(factory, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);

        await club.WaitForStageAsync(analysisId, "completed");
        var analysis = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
        Assert.False(analysis.TryGetProperty("failureReason", out _));
        var kinds = analysis.GetProperty("artifacts").EnumerateArray().Select(a => a.GetProperty("kind").GetString()).Order(StringComparer.Ordinal);
        Assert.Equal(["detection-results", "overlay-video"], kinds);
        await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete);
    }

    [Fact]
    public async Task Settling_inconsistent_legacy_success_cannot_advance_without_an_artifact()
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.CoachMember.Id, kind: "render");
        await Seed.ExecuteAsync(factory,
            """
            UPDATE app.analysis SET stage = 'rendering' WHERE id = @analysisId;
            UPDATE app.job SET state = 'succeeded' WHERE id = @jobId;
            """, new { analysisId, jobId });
        var step = factory.Services.GetRequiredService<SettleJobStep>();
        step.Data = new AnalysisData { AnalysisId = analysisId, JobId = jobId };

        await Assert.ThrowsAsync<InvalidOperationException>(() => step.RunAsync(new StepExecutionContext()));

        Assert.Equal("rendering", await club.StageAsync(analysisId));
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_final_job_failure_preserves_its_safe_cause_for_both_roles_and_the_requester_email(bool render)
    {
        await using var relay = new SmtpCaptureServer();
        await using var factory = await CreateAsync(postgres, objectStore, relay.Port);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var jobId = await club.WaitForJobAsync(analysisId, "detection");
        if (render)
        {
            var (_, detection) = await club.Manager.ClaimAsync(jobId);
            await AnalysisDriver.SucceedAsync(factory, detection, "detection-results", "{}"u8.ToArray());
            jobId = await club.WaitForJobAsync(analysisId, "render");
        }

        await club.FailAsync(jobId, 2);
        Assert.Equal(render ? "rendering" : "waiting", await club.StageAsync(analysisId));
        var (attemptId, credential) = await club.Manager.ClaimAsync(jobId);
        if (render)
        {
            factory.Time.Advance(JobAttempt.ClaimLifetime);
            var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
            await AnalysisDriver.WaitForAsync(async () =>
            {
                await coordinator.ExpireStaleClaimsAsync(TestContext.Current.CancellationToken);
                return await Seed.QueryAsync<string?>(factory,
                    "SELECT result FROM app.job_attempt WHERE id = @attemptId", new { attemptId }) == "expired";
            });
        }
        else
        {
            using var job = StaffSession.For(factory, credential);
            using var response = await job.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "failed", resourceNeedsUnmet = true, failureReason = "model crashed" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await club.WaitForStageAsync(analysisId, "failed");
        var stage = render ? "Rendering" : "Detection";
        var cause = render ? "no progress for 5 minutes" : "the Staff Manager couldn't provide the declared resources";
        await AssertVisibleFailureAsync(factory, club, analysisId, relay,
            $"{stage} didn't succeed after 3 attempts. Reason: {cause}. Contact a club administrator before requesting another analysis.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("model crashed")]
    public async Task Missing_or_unrecognized_job_causes_use_the_safe_fallback(string? storedCause)
    {
        await using var relay = new SmtpCaptureServer();
        await using var factory = await CreateAsync(postgres, objectStore, relay.Port);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.CoachMember.Id);
        await Seed.ExecuteAsync(factory, """
            UPDATE app.job SET state = 'failed', attempt_count = 3, failure_reason = @storedCause WHERE id = @jobId;
            """, new { jobId, storedCause });
        var step = factory.Services.GetRequiredService<SettleJobStep>();
        step.Data = new AnalysisData { AnalysisId = analysisId, JobId = jobId };
        await step.RunAsync(new StepExecutionContext());

        await AssertVisibleFailureAsync(factory, club, analysisId, relay,
            "Detection didn't succeed after 3 attempts. Contact a club administrator before requesting another analysis.");
    }

    private static async Task AssertVisibleFailureAsync(
        PlatformFactory factory, AnalysisDriver club, Guid analysisId, SmtpCaptureServer relay, string reason)
    {
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        var path = $"/analyses/{analysisId}";
        using var clientResponse = await club.Coach.GetAsync(path);
        using var managementResponse = await admin.GetAsync(path);
        foreach (var response in new[] { clientResponse, managementResponse })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var analysis = await ManagementSession.JsonAsync(response);
            Assert.Equal("failed", analysis.GetProperty("stage").GetString());
            Assert.Equal(reason, analysis.GetProperty("failureReason").GetString());
        }

        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();
        await dispatcher.DispatchDueAsync(TestContext.Current.CancellationToken);
        var email = Assert.Single(relay.Messages, message => message.Subject?.StartsWith("Analysis failed:", StringComparison.Ordinal) == true);
        Assert.Equal(club.CoachMember.Email, Assert.Single(email.To.Mailboxes).Address);
        Assert.Contains(reason, email.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("model crashed", email.TextBody, StringComparison.Ordinal);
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
            "archive-match" => await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/archive"),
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

    internal static Task<PlatformFactory> CreateAsync(PostgresFixture postgres, RustFsFixture objectStore, int? smtpPort = null) =>
        PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            smtpPort ?? SmtpCaptureServer.UnreachablePort(),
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
    public async Task FailAsync(Guid jobId, int times)
    {
        for (var i = 0; i < times; i++)
        {
            var (_, credential) = await Manager.ClaimAsync(jobId);
            using var job = StaffSession.For(Factory, credential);
            Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "model crashed" })).StatusCode);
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
