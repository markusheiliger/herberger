using System.Net;
using System.Text;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Matches;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Recovery;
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
    public async Task A_stored_success_without_an_artifact_cannot_advance_the_analysis()
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var jobId = await club.WaitForJobAsync(analysisId, "detection");
        var (attemptId, _) = await club.Manager.ClaimAsync(jobId);

        // Simulate an outcome already stored by a Platform version that accepted missing artifacts.
        await factory.Services.GetRequiredService<JobCoordinator>().ReportOutcomeAsync(
            attemptId, AttemptResult.Succeeded, null, """{"result":"succeeded","artifactUploadIds":[]}""", TestContext.Current.CancellationToken);

        await club.WaitForStageAsync(analysisId, "failed");
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE kind = 'render'"));
    }

    [Theory]
    [InlineData("detection", "Detection didn't succeed after 3 attempts.")]
    [InlineData("render", "Rendering the results didn't succeed after 3 attempts.")]
    public async Task A_final_job_failure_gives_the_coach_a_next_step_when_administrators_opt_out(string kind, string failure)
    {
        await using var factory = await CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false WHERE is_administrator");
        var analysisId = await club.RequestAsync();
        var detectionJob = await club.WaitForJobAsync(analysisId, "detection");
        if (kind == "render")
        {
            var (_, detection) = await club.Manager.ClaimAsync(detectionJob);
            await AnalysisDriver.SucceedAsync(factory, detection, "detection-results", Encoding.UTF8.GetBytes("""{"players":[]}"""));
        }

        var jobId = kind == "detection" ? detectionJob : await club.WaitForJobAsync(analysisId, kind);
        await club.FailAsync(jobId, 2);
        Assert.Equal(kind == "detection" ? "waiting" : "rendering", await club.StageAsync(analysisId));
        await club.FailAsync(jobId, 1);

        await club.WaitForStageAsync(analysisId, "failed");
        var analysis = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
        Assert.Equal($"{failure} Contact a club administrator for help.", analysis.GetProperty("failureReason").GetString());
        Assert.DoesNotContain("model crashed", analysis.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery WHERE template = 'job-failed'"));
        if (kind == "detection")
        {
            Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE kind = 'render'"));
        }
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
        using var response = await WithdrawAsync(club, administrator, action);
        Assert.True(response.IsSuccessStatusCode, $"{action} returned {response.StatusCode}.");

        Assert.Equal("withdrawn", await club.StageAsync(analysisId));
        Assert.Equal("withdrawn", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        using var job = StaffSession.For(factory, credential);
        Assert.Equal(HttpStatusCode.Unauthorized, (await job.GetAsync("/job")).StatusCode);
        await AnalysisDriver.WaitForAsync(async () =>
        {
            factory.Time.Advance(StartupReconciler.RecoveryInterval);
            return await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete;
        });
    }

    [Theory]
    [InlineData("archive-match", false)]
    [InlineData("archive-team", false)]
    [InlineData("delete-video", false)]
    [InlineData("archive-match", true)]
    [InlineData("archive-team", true)]
    [InlineData("delete-video", true)]
    public async Task Withdrawal_committing_first_prevents_new_analysis_or_first_job(string action, bool createFirstJob)
    {
        await using var factory = await CreateWithoutWorkflowRunnerAsync();
        using var club = await AnalysisDriver.ClubAsync(factory);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var create = NewAnalysis(club);
        var cancellation = TestContext.Current.CancellationToken;
        if (createFirstJob)
        {
            Assert.True(await database.WriteAsync(s => create.ExecuteAsync(s, cancellation), cancellation));
        }

        var step = NewDetectionStep(factory, create.Id);
        Task<bool>? creation = null;
        await database.WriteAsync(async session =>
        {
            var withdrawal = await HideFootageAsync(club, session, action, cancellation);
            await withdrawal.ExecuteAsync(session, cancellation);
            creation = TryCreateAsync();
            await WaitForBlockedOrCompletedAsync(factory, session.Connection.ProcessID, creation);
        }, cancellation);

        Assert.False(await creation!);
        if (createFirstJob)
        {
            Assert.Equal("withdrawn", await club.StageAsync(create.Id));
            Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job WHERE analysis_id = @Id", new { create.Id }));
        }
        else
        {
            Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.analysis WHERE id = @Id", new { create.Id }));
        }

        async Task<bool> TryCreateAsync()
        {
            if (!createFirstJob)
            {
                return await database.WriteAsync(s => create.ExecuteAsync(s, cancellation), cancellation);
            }

            await step.RunAsync(new StepExecutionContext { CancellationToken = cancellation });
            return !step.Data.Finished;
        }
    }

    [Theory]
    [InlineData("archive-match")]
    [InlineData("archive-team")]
    [InlineData("delete-video")]
    public async Task Analysis_committing_first_is_withdrawn(string action)
    {
        await using var factory = await CreateWithoutWorkflowRunnerAsync();
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var create = NewAnalysis(club);
        var cancellation = TestContext.Current.CancellationToken;
        Task<HttpResponseMessage>? withdrawing = null;
        await database.WriteAsync(async session =>
        {
            Assert.True(await create.ExecuteAsync(session, cancellation));
            withdrawing = WithdrawAsync(club, administrator, action);
            await WaitForBlockedOrCompletedAsync(factory, session.Connection.ProcessID, withdrawing);
        }, cancellation);

        using var response = await withdrawing!;
        Assert.True(response.IsSuccessStatusCode, $"{action} returned {response.StatusCode}.");
        Assert.Equal("withdrawn", await club.StageAsync(create.Id));
    }

    [Theory]
    [InlineData("archive-match")]
    [InlineData("archive-team")]
    [InlineData("delete-video")]
    public async Task First_job_committing_first_is_withdrawn(string action)
    {
        await using var factory = await CreateWithoutWorkflowRunnerAsync();
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var create = NewAnalysis(club);
        var cancellation = TestContext.Current.CancellationToken;
        Assert.True(await database.WriteAsync(s => create.ExecuteAsync(s, cancellation), cancellation));

        var step = NewDetectionStep(factory, create.Id);
        Task<ExecutionResult>? creatingJob = null;
        Task<HttpResponseMessage>? withdrawing = null;
        var withdrawalBlocker = 0;
        var creator = await database.WriteAsync(async session =>
        {
            // Pause the first-job insert after the step has decided to create it.
            await session.Connection.ExecuteAsync(new CommandDefinition(
                "LOCK TABLE app.job IN SHARE MODE", transaction: session.Transaction, cancellationToken: cancellation));
            creatingJob = step.RunAsync(new StepExecutionContext { CancellationToken = cancellation });
            var creator = await WaitForBlockedOrCompletedAsync(factory, session.Connection.ProcessID, creatingJob);
            Assert.NotEqual(0, creator);
            withdrawing = WithdrawAsync(club, administrator, action);
            // Either the creator's source locks or this test's table lock stops withdrawal.
            withdrawalBlocker = await WaitForBlockedOrCompletedAsync(factory, creator, withdrawing, session.Connection.ProcessID, creator);
            return creator;
        }, cancellation);

        await creatingJob!;
        using var response = await withdrawing!;
        Assert.True(response.IsSuccessStatusCode, $"{action} returned {response.StatusCode}.");
        Assert.Equal(creator, withdrawalBlocker);
        Assert.Equal("withdrawn", await club.StageAsync(create.Id));
        Assert.Equal("withdrawn", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @Id", new { Id = step.Data.JobId }));
    }

    [Theory]
    [InlineData("archive-match")]
    [InlineData("archive-team")]
    public async Task Archive_committing_first_prevents_a_render_job(string action)
    {
        await using var factory = await CreateWithoutWorkflowRunnerAsync();
        using var club = await AnalysisDriver.ClubAsync(factory);
        var step = await NewRenderSettlementAsync(club);
        var cancellation = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<ExecutionResult>? settling = null;
        await database.WriteAsync(async session =>
        {
            var withdrawal = await HideFootageAsync(club, session, action, cancellation);
            settling = step.RunAsync(new StepExecutionContext { CancellationToken = cancellation });
            await WaitForBlockedOrCompletedAsync(factory, session.Connection.ProcessID, settling);
            await withdrawal.ExecuteAsync(session, cancellation);
        }, cancellation);

        await settling!;
        Assert.True(step.Data.Finished);
        Assert.Equal("withdrawn", await club.StageAsync(step.Data.AnalysisId));
        Assert.Empty(await RenderJobStatesAsync(club, step.Data.AnalysisId));
    }

    [Theory]
    [InlineData("archive-match")]
    [InlineData("archive-team")]
    public async Task Render_job_committing_first_is_withdrawn(string action)
    {
        await using var factory = await CreateWithoutWorkflowRunnerAsync();
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var step = await NewRenderSettlementAsync(club);
        var cancellation = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<ExecutionResult>? settling = null;
        Task<HttpResponseMessage>? archiving = null;
        var archiveBlocker = 0;
        var settler = await database.WriteAsync(async session =>
        {
            // Hold the render insert open while the archive tries to acquire its parent row.
            await session.Connection.ExecuteAsync(new CommandDefinition(
                "LOCK TABLE app.job IN SHARE MODE", transaction: session.Transaction, cancellationToken: cancellation));
            settling = step.RunAsync(new StepExecutionContext { CancellationToken = cancellation });
            var settler = await WaitForBlockedOrCompletedAsync(factory, session.Connection.ProcessID, settling);
            Assert.NotEqual(0, settler);
            archiving = WithdrawAsync(club, administrator, action);
            archiveBlocker = await WaitForBlockedOrCompletedAsync(factory, settler, archiving, session.Connection.ProcessID, settler);
            return settler;
        }, cancellation);

        await settling!;
        using var response = await archiving!;
        Assert.True(response.IsSuccessStatusCode, $"{action} returned {response.StatusCode}.");
        Assert.Equal("withdrawn", await club.StageAsync(step.Data.AnalysisId));
        Assert.Equal(["withdrawn"], await RenderJobStatesAsync(club, step.Data.AnalysisId));
        Assert.Equal(settler, archiveBlocker);
    }

    private static async Task<SettleJobStep> NewRenderSettlementAsync(AnalysisDriver club)
    {
        var factory = club.Factory;
        var cancellation = TestContext.Current.CancellationToken;
        var create = NewAnalysis(club);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Assert.True(await database.WriteAsync(s => create.ExecuteAsync(s, cancellation), cancellation));

        var detection = NewDetectionStep(factory, create.Id);
        await detection.RunAsync(new StepExecutionContext { CancellationToken = cancellation });
        var (_, credential) = await club.Manager.ClaimAsync(detection.Data.JobId);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", "{}"u8.ToArray());

        var settle = factory.Services.GetRequiredService<SettleJobStep>();
        settle.Data = detection.Data;
        return settle;
    }

    private static Task<string[]> RenderJobStatesAsync(AnalysisDriver club, Guid analysisId) =>
        Seed.QueryAsync<string[]>(club.Factory, """
            SELECT ARRAY(SELECT state::text FROM app.job WHERE analysis_id = @analysisId AND kind = 'render')
            """, new { analysisId });

    private static async Task<HttpResponseMessage> WithdrawAsync(AnalysisDriver club, ManagementSession administrator, string action) =>
        action switch
        {
            "archive-match" => await club.Coach.SendAsync(HttpMethod.Post, $"/matches/{club.MatchId}/archive"),
            "archive-team" => await administrator.SendAsync(
                HttpMethod.Post,
                $"/teams/{club.TeamId}/archive",
                ifMatch: await Seed.QueryAsync<int>(club.Factory, "SELECT version FROM app.team WHERE id = @TeamId", new { club.TeamId })),
            "delete-video" => await administrator.SendAsync(
                HttpMethod.Delete,
                $"/videos/{club.VideoId}",
                ifMatch: await Seed.QueryAsync<int>(club.Factory, "SELECT version FROM app.video WHERE id = @VideoId", new { club.VideoId })),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };

    private static async Task<WithdrawAnalysisCommand> HideFootageAsync(
        AnalysisDriver club, DbSession session, string action, CancellationToken cancellation)
    {
        var now = club.Factory.Time.GetUtcNow();
        switch (action)
        {
            case "archive-match":
                Assert.NotNull(await new ArchiveMatchCommand(club.MatchId, now).ExecuteAsync(session, cancellation));
                return WithdrawAnalysisCommand.ForMatch(club.MatchId, now);
            case "archive-team":
                Assert.NotNull(await new ArchiveTeamCommand(club.TeamId, now, 1).ExecuteAsync(session, cancellation));
                return WithdrawAnalysisCommand.ForTeam(club.TeamId, now);
            case "delete-video":
                Assert.NotNull(await new DeleteVideoCommand(club.VideoId, now, 1).ExecuteAsync(session, cancellation));
                return WithdrawAnalysisCommand.ForVideo(club.VideoId, now);
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    private static async Task<int> WaitForBlockedOrCompletedAsync(
        PlatformFactory factory, int blocker, Task work, int otherBlocker = 0, int ignoreWaiter = 0)
    {
        var waiterOrBlocker = 0;
        await AnalysisDriver.WaitForAsync(async () =>
        {
            waiterOrBlocker = await Seed.QueryAsync<int>(factory, """
                SELECT COALESCE((
                    SELECT CASE WHEN @otherBlocker = 0 THEN pid ELSE blocking END
                    FROM pg_stat_activity CROSS JOIN LATERAL unnest(pg_blocking_pids(pid)) AS locks(blocking)
                    WHERE datname = current_database() AND pid <> @ignoreWaiter
                      AND blocking IN (@blocker, @otherBlocker)
                    LIMIT 1
                ), 0)
                """, new { blocker, otherBlocker, ignoreWaiter });
            return waiterOrBlocker != 0 || work.IsCompleted;
        });
        return waiterOrBlocker;
    }

    private static CreateAnalysisCommand NewAnalysis(AnalysisDriver club) =>
        new(Guid.NewGuid(), club.VideoId, club.CoachMember.Id, club.Factory.Time.GetUtcNow());

    private static CreateDetectionJobStep NewDetectionStep(PlatformFactory factory, Guid analysisId)
    {
        var step = factory.Services.GetRequiredService<CreateDetectionJobStep>();
        step.Data = new AnalysisData { AnalysisId = analysisId };
        return step;
    }

    private Task<PlatformFactory> CreateWithoutWorkflowRunnerAsync() =>
        PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });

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
