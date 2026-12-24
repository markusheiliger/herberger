using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(ContractDependenciesCollection.Name)]
public sealed class JobOutcomeContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Staff;

    [Fact]
    public async Task Repeated_outcome_preserves_the_first_result_and_advances_the_workflow_once()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        using var coach = await ClientSession.SignInAsync(factory, club.Coach);
        using var requested = await coach.SendAsync(HttpMethod.Post, $"/videos/{club.VideoId}/analyses");
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var analysisId = (await ManagementSession.JsonAsync(requested)).GetProperty("analysisId").GetGuid();
        var detection = await WaitForAsync(factory, analysisId, "SELECT (SELECT id FROM app.job WHERE analysis_id = @analysisId AND kind = 'detection')");
        var (attemptId, credential) = await manager.ClaimAsync(detection);
        using var job = StaffSession.For(factory, credential);
        var upload = await job.UploadArtifactAsync("detection-results", """{"players":[]}"""u8.ToArray());

        var oversized = new { result = "succeeded", artifactUploadIds = new[] { upload, upload } };
        var invalid = await ReportAsync(job, HttpStatusCode.BadRequest, oversized);
        Assert.True(invalid.GetProperty("errors").TryGetProperty("artifactUploadIds", out _));

        var first = await ReportAsync(job, HttpStatusCode.OK, new { result = "succeeded", artifactUploadIds = new[] { upload } });
        var artifact = await WaitForAsync(factory, analysisId, "SELECT (SELECT id FROM app.artifact WHERE analysis_id = @analysisId AND kind = 'detection-results')");
        var render = await WaitForAsync(factory, analysisId, "SELECT (SELECT id FROM app.job WHERE analysis_id = @analysisId AND kind = 'render')");
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        var repeated = await ReportAsync(job, HttpStatusCode.OK, oversized);

        Assert.Equal(first.GetRawText(), repeated.GetRawText());
        Assert.Equal(attemptId, await Seed.QueryAsync<Guid>(factory, "SELECT job_attempt_id FROM app.artifact WHERE id = @artifact", new { artifact }));
        Assert.Equal(new[] { artifact }, await Seed.QueryAsync<Guid[]>(factory, "SELECT array_agg(id) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));
        Assert.Equal(new[] { render }, await Seed.QueryAsync<Guid[]>(factory, "SELECT array_agg(id) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId }));

        var (_, renderCredential) = await manager.ClaimAsync(render);
        using var renderJob = StaffSession.For(factory, renderCredential);
        using var descriptor = await renderJob.GetAsync("/job");
        Assert.Equal(HttpStatusCode.OK, descriptor.StatusCode);
        await _contract.AssertMatchesAsync(descriptor);
        var inputs = (await ManagementSession.JsonAsync(descriptor)).GetProperty("inputs").EnumerateArray();
        Assert.Equal(new[] { club.VideoId, artifact }.Order(), inputs.Select(i => i.GetProperty("inputId").GetGuid()).Order());
    }

    [Fact]
    public async Task Outcome_rejects_foreign_and_wrong_kind_artifacts_and_records_unmet_resources_as_failure()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, detection) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var other = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [4]);
        var (_, render) = await StaffSeed.JobAsync(factory, other.Id, club.Coach.Id, kind: "render");
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(detection);
        var (_, otherCredential) = await manager.ClaimAsync(render);
        using var job = StaffSession.For(factory, credential);
        using var otherJob = StaffSession.For(factory, otherCredential);
        var upload = await otherJob.UploadArtifactAsync("overlay-video", [1, 2, 3]);
        var report = new { result = "succeeded", artifactUploadIds = new[] { upload } };

        await ReportAsync(job, HttpStatusCode.Conflict, report);
        await Seed.ExecuteAsync(factory, "UPDATE app.upload_session SET owner_job_attempt_id = @attemptId WHERE id = @upload", new { attemptId, upload });
        await ReportAsync(job, HttpStatusCode.Conflict, report);

        var failed = await ReportAsync(job, HttpStatusCode.OK, new { result = "succeeded", resourceNeedsUnmet = true });
        Assert.Equal("failed", failed.GetProperty("result").GetString());
        Assert.True(failed.GetProperty("resourceNeedsUnmet").GetBoolean());
        Assert.Equal("failed", await Seed.QueryAsync<string>(factory, "SELECT result FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<JsonElement> ReportAsync(StaffSession job, HttpStatusCode expected, object body)
    {
        using var response = await job.SendAsync(HttpMethod.Post, "/job/outcome", body);
        Assert.Equal(expected, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        return await ManagementSession.JsonAsync(response);
    }

    private static async Task<Guid> WaitForAsync(PlatformFactory factory, Guid analysisId, string sql)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            if (await Seed.QueryAsync<Guid?>(factory, sql, new { analysisId }) is { } id)
            {
                return id;
            }

            await Task.Delay(100, timeout.Token);
        }
    }
}
