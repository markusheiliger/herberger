using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Staff;

/// <summary>
/// A job credential reaches only its own job's inputs and endpoints, stops working when the attempt ends, and
/// afterwards only a repeated outcome report returns the stored outcome (User Story 5 scenarios 5 and 6, FR-029,
/// FR-031, FR-042).
/// </summary>
[Collection(ContractDependenciesCollection.Name)]
public sealed class JobCredentialIsolationTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Staff;

    [Fact]
    public async Task Job_credential_reads_only_its_own_job_and_ends_with_the_attempt()
    {
        await using var factory = await CreateAsync();
        var content = new byte[10_000];
        Random.Shared.NextBytes(content);
        var club = await StaffSeed.ClubAsync(factory, content);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [9, 9, 9]);
        var (_, jobA) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (_, jobB) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (_, credentialA) = await manager.ClaimAsync(jobA);
        var (_, credentialB) = await manager.ClaimAsync(jobB);
        using var a = StaffSession.For(factory, credentialA);
        using var b = StaffSession.For(factory, credentialB);

        var descriptor = await a.GetAsync("/job");
        await _contract.AssertMatchesAsync(descriptor);
        var job = await ManagementSession.JsonAsync(descriptor);
        Assert.Equal(jobA, job.GetProperty("jobId").GetGuid());
        Assert.Equal(1, job.GetProperty("attemptNumber").GetInt32());
        var input = Assert.Single(job.GetProperty("inputs").EnumerateArray());
        Assert.Equal(club.VideoId, input.GetProperty("inputId").GetGuid());
        Assert.Equal(content.LongLength, input.GetProperty("sizeBytes").GetInt64());
        Assert.DoesNotContain("media/", await descriptor.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var read = await a.GetAsync($"/job/inputs/{club.VideoId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await _contract.AssertMatchesAsync(read);
        Assert.Equal(content, await read.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"{StaffSession.Prefix}/job/inputs/{club.VideoId}");
        rangeRequest.Headers.Range = new RangeHeaderValue(100, 199);
        var range = await a.Client.SendAsync(rangeRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        await _contract.AssertMatchesAsync(range);
        Assert.Equal(content[100..200], await range.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        await MediaHeadContract.AssertMatchesAsync(
            _contract, a.Client, $"{StaffSession.Prefix}/job/inputs/{club.VideoId}", "video/mp4", content.LongLength);

        var otherInput = await a.GetAsync($"/job/inputs/{otherVideo.Id}");
        await _contract.AssertMatchesAsync(otherInput);
        Assert.Equal(HttpStatusCode.NotFound, otherInput.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/job/inputs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync($"/job/inputs/{otherVideo.Id}")).StatusCode);

        foreach (var path in new[] { StaffSession.Prefix + "/manager/me", StaffSession.Prefix + "/manager/jobs/available", ClientSession.Prefix + "/me", ManagementSession.Prefix + "/me" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.Client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
        }

        using var managerOnJob = StaffSession.For(factory, registration.Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await managerOnJob.GetAsync("/job")).StatusCode);

        var progress = await a.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 40, message = "halfway" });
        await _contract.AssertMatchesAsync(progress);
        Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        var badProgress = await a.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 150 });
        await _contract.AssertMatchesAsync(badProgress);
        Assert.Equal(HttpStatusCode.BadRequest, badProgress.StatusCode);

        var wrongKind = await a.SendAsync(
            HttpMethod.Post, "/job/artifacts/uploads", new { fileName = "overlay.mp4", sizeBytes = 10, contentType = "video/mp4", kind = "overlay-video" });
        await _contract.AssertMatchesAsync(wrongKind);
        Assert.Equal(HttpStatusCode.BadRequest, wrongKind.StatusCode);
        var uploadA = await a.UploadArtifactAsync("detection-results", [1, 2, 3, 4]);
        var uploadB = await b.UploadArtifactAsync("detection-results", [5, 6]);
        var progressA = await a.GetAsync($"/job/artifacts/uploads/{uploadA}");
        await _contract.AssertMatchesAsync(progressA);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/job/artifacts/uploads/{uploadB}")).StatusCode);

        var foreign = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadB } });
        await _contract.AssertMatchesAsync(foreign);
        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);

        var outcome = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadA } });
        await _contract.AssertMatchesAsync(outcome);
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        var stored = await outcome.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobA", new { jobA }));

        foreach (var ended in new[] { await a.GetAsync("/job"), await a.GetAsync($"/job/inputs/{club.VideoId}"), await a.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 50 }) })
        {
            await _contract.AssertMatchesAsync(ended);
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        }

        var repeated = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "changed my mind" });
        await _contract.AssertMatchesAsync(repeated);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(stored, await repeated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobA", new { jobA }));
    }

    [Theory]
    [InlineData("detection", "detection-results", "application/json")]
    [InlineData("render", "overlay-video", "video/mp4")]
    public async Task Successful_outcome_requires_exactly_one_completed_artifact(string kind, string artifactKind, string contentType)
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id, kind);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        using var created = await job.SendAsync(
            HttpMethod.Post, "/job/artifacts/uploads", new { fileName = "result.bin", sizeBytes = 1, contentType, kind = artifactKind });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        await AssertRejectedAsync(new { result = "succeeded" }, HttpStatusCode.BadRequest);
        await AssertRejectedAsync(new { result = "succeeded", artifactUploadIds = Array.Empty<Guid>() }, HttpStatusCode.BadRequest);
        await AssertRejectedAsync(new { result = "succeeded", artifactUploadIds = new[] { uploadId } }, HttpStatusCode.Conflict);

        using var cancelled = await job.SendAsync(HttpMethod.Delete, $"/job/artifacts/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        await _contract.AssertMatchesAsync(cancelled);

        var validUpload = await job.UploadArtifactAsync(artifactKind, [1]);
        var extraUpload = await job.UploadArtifactAsync(artifactKind, [2]);
        await AssertRejectedAsync(new { result = "succeeded", artifactUploadIds = new[] { validUpload, validUpload } }, HttpStatusCode.BadRequest);
        await AssertRejectedAsync(new { result = "succeeded", artifactUploadIds = new[] { validUpload, extraUpload } }, HttpStatusCode.BadRequest);

        using var outcome = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { validUpload } });
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        await _contract.AssertMatchesAsync(outcome);
        var stored = await ManagementSession.JsonAsync(outcome);
        Assert.Equal(validUpload, Assert.Single(stored.GetProperty("artifactUploadIds").EnumerateArray()).GetGuid());
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));

        async Task AssertRejectedAsync(object body, HttpStatusCode status)
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome", body);
            Assert.Equal(status, rejected.StatusCode);
            await _contract.AssertMatchesAsync(rejected);
            Assert.Equal("claimed", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
            Assert.Null(await Seed.QueryAsync<DateTimeOffset?>(factory, "SELECT ended_at FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
        }
    }

    [Fact]
    public async Task Credential_of_an_expired_or_failed_attempt_gets_401_everywhere()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);

        var (_, expiring) = await manager.ClaimAsync(jobId);
        using var expired = StaffSession.For(factory, expiring);
        factory.Time.Advance(TimeSpan.FromMinutes(5));
        var afterExpiry = await expired.GetAsync("/job");
        await _contract.AssertMatchesAsync(afterExpiry);
        Assert.Equal(HttpStatusCode.Unauthorized, afterExpiry.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);

        await factory.Services.GetRequiredService<JobCoordinator>().ExpireStaleClaimsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("available", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        var (_, failing) = await manager.ClaimAsync(jobId);
        using var failed = StaffSession.For(factory, failing);
        var report = await failed.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", resourceNeedsUnmet = true });
        await _contract.AssertMatchesAsync(report);
        var outcome = await ManagementSession.JsonAsync(report);
        Assert.Equal("failed", outcome.GetProperty("result").GetString());
        Assert.True(outcome.GetProperty("resourceNeedsUnmet").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await failed.GetAsync("/job")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await failed.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
