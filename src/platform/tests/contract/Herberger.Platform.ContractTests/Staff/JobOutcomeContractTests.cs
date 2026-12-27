using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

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
        const string jobSnapshot = "SELECT row_to_json(job)::text FROM app.job AS job WHERE id = @jobId";
        var settledJob = await Seed.QueryAsync<string>(factory, jobSnapshot, new { jobId });

        var ct = TestContext.Current.CancellationToken;
        var original = await first.Content.ReadAsStringAsync(ct);
        foreach (var path in new[] { "/job/outcome", "/Job/OutCome" })
        {
            using var repeated = await job.SendAsync(HttpMethod.Post, path, new { result = "failed", resourceNeedsUnmet = true });
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            Assert.Equal(original, await repeated.Content.ReadAsStringAsync(ct));
        }

        using var descriptor = await job.GetAsync("/job");
        Assert.Equal(HttpStatusCode.Unauthorized, descriptor.StatusCode);
        await _contract.AssertMatchesAsync(descriptor);
        Assert.Equal(settledJob, await Seed.QueryAsync<string>(factory, jobSnapshot, new { jobId }));
        Assert.Equal(artifactId, await ArtifactIdAsync(factory, analysisId));
        Assert.Equal(renderJobId, await WaitForJobAsync(factory, analysisId, "render"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_report_already_reading_its_body_replays_the_winner_even_if_its_payload_is_invalid(bool invalidArtifact)
    {
        var body = invalidArtifact ? $$"""{"result":"succeeded","artifactUploadIds":["{{Guid.NewGuid()}}"]}""" : "{";
        using var pausedBody = new PausedOutcomeBody(Encoding.UTF8.GetBytes(body));
        await using var provisioned = await CreateAsync();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            configureServices: services => services.AddSingleton<IStartupFilter>(new OutcomeOverlapFilter(pausedBody)));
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

        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{StaffSession.Prefix}/job/outcome?overlap=1")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        var overlapping = job.Client.SendAsync(request, ct);
        string winningBody;
        try
        {
            await pausedBody.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            using var winner = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
            Assert.Equal(HttpStatusCode.OK, winner.StatusCode);
            winningBody = await winner.Content.ReadAsStringAsync(ct);
        }
        finally
        {
            pausedBody.Resume.TrySetResult();
        }

        using var replay = await overlapping;
        await _contract.AssertMatchesAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(winningBody, await replay.Content.ReadAsStringAsync(ct));
        await WaitForJobAsync(factory, analysisId, "render");
        Assert.Equal(1, await Seed.QueryAsync<int>(factory,
            "SELECT count(*) FROM app.job WHERE analysis_id = @analysisId AND kind = 'render'", new { analysisId }));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory,
            "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*) FROM app.access_denial"));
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

    private sealed class PausedOutcomeBody(byte[] body) : MemoryStream(body)
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class OutcomeOverlapFilter(PausedOutcomeBody body) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(nextRequest => context =>
            {
                if (context.Request.Query.ContainsKey("overlap"))
                {
                    context.Request.Body = body;
                }

                return nextRequest(context);
            });
            next(app);
        };
    }
}
