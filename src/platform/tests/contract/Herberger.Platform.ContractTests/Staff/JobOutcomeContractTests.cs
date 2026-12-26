using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(ContractDependenciesCollection.Name)]
public sealed class JobOutcomeContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Staff;

    [Fact]
    public async Task Repeated_outcome_preserves_the_first_artifact_and_render_job()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        using var coach = await ClientSession.SignInAsync(factory, club.Coach);
        using var requested = await coach.SendAsync(HttpMethod.Post, $"/videos/{club.VideoId}/analyses");
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var analysisId = (await ManagementSession.JsonAsync(requested)).GetProperty("analysisId").GetGuid();
        var jobId = await WaitForJobAsync(factory, analysisId, "detection");
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        var uploadId = await job.UploadArtifactAsync("detection-results", "{}"u8.ToArray());

        using var first = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        await _contract.AssertMatchesAsync(first);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var renderJobId = await WaitForJobAsync(factory, analysisId, "render");
        var artifactId = await ArtifactIdAsync(factory, analysisId);

        using var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", resourceNeedsUnmet = true });
        await _contract.AssertMatchesAsync(repeated);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(await first.Content.ReadAsStringAsync(ct), await repeated.Content.ReadAsStringAsync(ct));
        Assert.Equal(artifactId, await ArtifactIdAsync(factory, analysisId));
        Assert.Equal(renderJobId, await WaitForJobAsync(factory, analysisId, "render"));
    }

    [Fact]
    public async Task Outcome_rejects_invalid_uploads_audits_out_of_scope_references_and_records_unmet_resources_as_failure()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, detectionId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [4]);
        var (_, otherId) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(detectionId);
        var (_, otherCredential) = await manager.ClaimAsync(otherId);
        using var job = StaffSession.For(factory, credential);
        using var other = StaffSession.For(factory, otherCredential);
        var foreignUpload = await other.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
        var wrongKind = await job.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
        using var unfinished = await job.SendAsync(HttpMethod.Post, "/job/artifacts/uploads",
            new { fileName = "result.json", sizeBytes = 2, contentType = "application/json", kind = "detection-results" });
        var openUpload = (await ManagementSession.JsonAsync(unfinished)).GetProperty("uploadId").GetGuid();
        await Seed.ExecuteAsync(factory, "UPDATE app.upload_session SET content_type = 'video/mp4' WHERE id = @wrongKind", new { wrongKind });

        var unknownUpload = Guid.NewGuid();
        foreach (var uploadId in new[] { foreignUpload, unknownUpload })
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
            await _contract.AssertMatchesAsync(rejected);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            var problem = await ManagementSession.JsonAsync(rejected);
            Assert.Equal("An artifact upload doesn't belong to this job attempt. Report only uploads this attempt created.",
                problem.GetProperty("detail").GetString());
        }

        Guid[][] candidates = [[], [wrongKind], [openUpload], [wrongKind, openUpload]];
        foreach (var uploadIds in candidates)
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = uploadIds });
            await _contract.AssertMatchesAsync(rejected);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        }

        Assert.Equal(2, await Seed.QueryAsync<int>(factory, "SELECT count(*) FROM app.access_denial"));
        Assert.Equal(2, await Seed.QueryAsync<int>(factory, """
            SELECT count(*) FROM app.access_denial AS denial
            WHERE caller_kind = 'job' AND caller_id = @attemptId AND reason = 'out-of-scope'
              AND operation = @operation
              AND strpos(row_to_json(denial)::text, @foreignUpload::text) = 0
              AND strpos(row_to_json(denial)::text, @unknownUpload::text) = 0
            """, new { attemptId, foreignUpload, unknownUpload, operation = $"POST {StaffSession.Prefix}/job/outcome" }));
        Assert.Null(await Seed.QueryAsync<string?>(factory,
            "SELECT outcome_payload::text FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));

        using var reported = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", resourceNeedsUnmet = true });
        await _contract.AssertMatchesAsync(reported);
        Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
        var outcome = await ManagementSession.JsonAsync(reported);
        Assert.Equal("failed", outcome.GetProperty("result").GetString());
        Assert.True(outcome.GetProperty("resourceNeedsUnmet").GetBoolean());
        Assert.Equal("failed", await Seed.QueryAsync<string>(factory, "SELECT result FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    [Fact]
    public async Task Oversized_first_reports_do_not_settle_and_replay_ignores_new_upload_metadata()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var result in new[] { "succeeded", "failed" })
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result, artifactUploadIds = ids });
            await _contract.AssertMatchesAsync(rejected);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        }

        using var tooLarge = await job.SendAsync(HttpMethod.Post, "/job/outcome",
            new { result = "failed", failureReason = new string('x', 16 * 1024) });
        await _contract.AssertMatchesAsync(tooLarge);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT outcome_payload::text FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
        Assert.Equal("claimed", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));

        using var first = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var replay = await job.SendAsync(HttpMethod.Post, "/job/outcome",
            new { result = "succeeded", artifactUploadIds = ids, failureReason = new string('x', 16 * 1024) });
        await _contract.AssertMatchesAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(await first.Content.ReadAsStringAsync(ct), await replay.Content.ReadAsStringAsync(ct));
    }

    private static Task<Guid> ArtifactIdAsync(PlatformFactory factory, Guid analysisId) =>
        Seed.QueryAsync<Guid>(factory, "SELECT id FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId });

    private static async Task<Guid> WaitForJobAsync(PlatformFactory factory, Guid analysisId, string kind)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            var id = await Seed.QueryAsync<Guid?>(
                factory, "SELECT (SELECT id FROM app.job WHERE analysis_id = @analysisId AND kind = @kind)", new { analysisId, kind });
            if (id is { } jobId)
            {
                return jobId;
            }

            await Task.Delay(100, timeout.Token);
        }
    }
}
