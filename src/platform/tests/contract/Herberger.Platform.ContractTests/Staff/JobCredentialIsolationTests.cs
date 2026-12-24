using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Storage;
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
        await _contract.AssertMatchesAsync(read);
        Assert.Equal(content, await read.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var head = await a.SendAsync(HttpMethod.Head, $"/job/inputs/{club.VideoId}");
        await _contract.AssertMatchesAsync(head);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(content.LongLength, head.Content.Headers.ContentLength);
        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"{StaffSession.Prefix}/job/inputs/{club.VideoId}");
        rangeRequest.Headers.Range = new RangeHeaderValue(100, 199);
        var range = await a.Client.SendAsync(rangeRequest, TestContext.Current.CancellationToken);
        await _contract.AssertMatchesAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(content[100..200], await range.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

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
        var cancelledId = await a.CreateArtifactUploadAsync("detection-results", 10);
        using var cancelled = await a.SendAsync(HttpMethod.Delete, $"/job/artifacts/uploads/{cancelledId}");
        await _contract.AssertMatchesAsync(cancelled);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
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

    [Fact]
    public async Task Job_inputs_support_conditional_ranges_and_bodyless_head_responses()
    {
        await using var factory = await CreateAsync();
        byte[] content = [1, 2, 3, 4];
        var club = await StaffSeed.ClubAsync(factory, content);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        var path = $"/job/inputs/{club.VideoId}";
        var ct = TestContext.Current.CancellationToken;
        using var initial = await job.GetAsync(path);
        var etag = Assert.IsType<EntityTagHeaderValue>(initial.Headers.ETag);
        var different = new EntityTagHeaderValue("\"not-the-current-etag\"");

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var changed = await SendAsync(method, headers =>
            {
                headers.Range = new RangeHeaderValue(0, 1);
                headers.IfRange = new RangeConditionHeaderValue(different);
            }, HttpStatusCode.OK);
            Assert.Equal(content.LongLength, changed.Content.Headers.ContentLength);
            Assert.Equal(method == HttpMethod.Get ? content : [], await changed.Content.ReadAsByteArrayAsync(ct));

            using var notModified = await SendAsync(method, headers => headers.IfNoneMatch.Add(etag), HttpStatusCode.NotModified);
            using var precondition = await SendAsync(method, headers => headers.IfMatch.Add(different), HttpStatusCode.PreconditionFailed);
            using var unsatisfiable = await SendAsync(method, headers => headers.Range = new RangeHeaderValue(content.Length + 1, null),
                HttpStatusCode.RequestedRangeNotSatisfiable);
        }

        var key = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @VideoId", new { club.VideoId });
        await factory.Services.GetRequiredService<ObjectStore>().DeleteAsync(key, ct);
        using var unavailable = await SendAsync(HttpMethod.Head, _ => { }, HttpStatusCode.ServiceUnavailable);
        Assert.NotNull(unavailable.Headers.RetryAfter);

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, Action<HttpRequestHeaders> setup, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(method, StaffSession.Prefix + path);
            setup(request.Headers);
            var response = await job.Client.SendAsync(request, ct);
            Assert.Equal(expected, response.StatusCode);
            await _contract.AssertMatchesAsync(response);
            if (method == HttpMethod.Head)
            {
                Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
            }

            return response;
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
