using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(ContractDependenciesCollection.Name)]
public sealed class JobOutcomeContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _staff = ResponseSchemaValidator.Staff;
    private static readonly ResponseSchemaValidator _management = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Only_a_valid_outcome_publishes_one_artifact_and_replays_without_side_effects()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        var first = await job.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
        var second = await job.UploadArtifactAsync("detection-results", "[]"u8.ToArray());
        Assert.Equal(0L, await ArtifactsAsync());
        string? conflictDetail = null;
        foreach (var ids in new[] { Array.Empty<Guid>(), new[] { Guid.NewGuid() }, new[] { first, first }, new[] { first, second } })
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = ids });
            await _staff.AssertMatchesAsync(rejected);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            var detail = (await ManagementSession.JsonAsync(rejected)).GetProperty("detail").GetString();
            conflictDetail ??= detail;
            Assert.Equal(conflictDetail, detail);
        }

        Assert.Equal(0L, await ArtifactsAsync());
        Assert.Equal(4, await Seed.QueryAsync<int>(factory,
            "SELECT count FROM app.job_attempt_rejection WHERE attempt_id = @attemptId AND error_type = 'https://herberger.app/problems/conflict'", new { attemptId }));

        using var badProgress = await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 50, message = "private text" });
        await _staff.AssertMatchesAsync(badProgress);
        Assert.Equal(HttpStatusCode.BadRequest, badProgress.StatusCode);
        using var badOutcome = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "private text" });
        await _staff.AssertMatchesAsync(badOutcome);
        Assert.Equal(HttpStatusCode.BadRequest, badOutcome.StatusCode);

        using var accepted = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { first } });
        await _staff.AssertMatchesAsync(accepted);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" });
        await _staff.AssertMatchesAsync(repeated);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await repeated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await ArtifactsAsync());
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt_event WHERE attempt_id = @attemptId AND kind = 'outcome'", new { attemptId }));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT attempt_count FROM app.job WHERE id = @jobId", new { jobId }));

        Task<long> ArtifactsAsync() => Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact WHERE job_attempt_id = @attemptId", new { attemptId });
    }

    [Fact]
    public async Task Private_log_and_grouped_history_are_visible_only_to_administrators()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registered = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        var bystander = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registered.Secret);
        using var otherManager = StaffSession.For(factory, bystander.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        using var coach = await ManagementSession.SignInAsync(factory, club.Coach);
        using var client = await ClientSession.SignInAsync(factory, club.Coach);
        var logPath = $"/job-attempts/{attemptId}/log";
        var historyPath = $"/job-attempts/{attemptId}/history";

        using var noLog = await admin.GetAsync(logPath);
        await _management.AssertMatchesAsync(noLog);
        Assert.Equal(HttpStatusCode.NotFound, noLog.StatusCode);
        foreach (var path in new[] { logPath, historyPath })
        {
            using var coachDenied = await coach.GetAsync(path);
            await _management.AssertMatchesAsync(coachDenied);
            Assert.Equal(HttpStatusCode.Forbidden, coachDenied.StatusCode);
            using var jobDenied = await job.Client.GetAsync(ManagementSession.Prefix + path, TestContext.Current.CancellationToken);
            await _management.AssertMatchesAsync(jobDenied);
            Assert.Equal(HttpStatusCode.Unauthorized, jobDenied.StatusCode);
        }

        var trace = (await ManagementSession.JsonAsync(await job.GetAsync("/job"))).GetProperty("traceId").GetString();
        var firstProgressAt = factory.Time.GetUtcNow();
        Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 20 })).StatusCode);
        factory.Time.Advance(TimeSpan.FromSeconds(5));
        var lastProgressAt = factory.Time.GetUtcNow();
        Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 70 })).StatusCode);

        var logBytes = "detector ready\n"u8.ToArray();
        using var large = await StartLogAsync(10 * 1024 * 1024 + 1);
        await _staff.AssertMatchesAsync(large);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        using var created = await StartLogAsync(logBytes.Length);
        await _staff.AssertMatchesAsync(created);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await job.PutPartAsync(uploadId, 1, logBytes)).StatusCode);
        var completePath = $"/job/artifacts/uploads/{uploadId}/complete";
        for (var i = 0; i < 2; i++)
        {
            using var complete = await job.SendAsync(HttpMethod.Post, completePath);
            await _staff.AssertMatchesAsync(complete);
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
            Assert.Equal("completed", (await ManagementSession.JsonAsync(complete)).GetProperty("status").GetString());
        }

        var firstRejectionAt = factory.Time.GetUtcNow();
        using var duplicateLog = await StartLogAsync(logBytes.Length);
        await _staff.AssertMatchesAsync(duplicateLog);
        Assert.Equal(HttpStatusCode.Conflict, duplicateLog.StatusCode);
        factory.Time.Advance(TimeSpan.FromSeconds(5));
        var lastRejectionAt = factory.Time.GetUtcNow();
        using var anotherLog = await StartLogAsync(logBytes.Length);
        Assert.Equal(HttpStatusCode.Conflict, anotherLog.StatusCode);

        using var log = await admin.GetAsync(logPath);
        await _management.AssertMatchesAsync(log);
        Assert.Equal(HttpStatusCode.OK, log.StatusCode);
        Assert.Equal("text/plain", log.Content.Headers.ContentType?.MediaType);
        Assert.Equal(logBytes, await log.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact"));
        using var clientLog = await client.Client.GetAsync($"{ClientSession.Prefix}/artifacts/{uploadId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, clientLog.StatusCode);

        using var failure = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", resourceNeedsUnmet = true });
        await _staff.AssertMatchesAsync(failure);
        Assert.Equal(HttpStatusCode.OK, failure.StatusCode);
        var outcome = await ManagementSession.JsonAsync(failure);
        Assert.Equal("failed", outcome.GetProperty("result").GetString());
        Assert.Equal("the Staff Manager couldn't provide the declared resources", outcome.GetProperty("failureReason").GetString());
        using var rejectedRelease = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{attemptId}");
        await _staff.AssertMatchesAsync(rejectedRelease);
        var releaseError = (await ManagementSession.JsonAsync(rejectedRelease)).GetProperty("type").GetString();
        var auditCount = await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.access_denial");
        using var foreignRelease = await otherManager.SendAsync(HttpMethod.Delete, $"/manager/claims/{attemptId}");
        await _staff.AssertMatchesAsync(foreignRelease);
        Assert.Equal(HttpStatusCode.NotFound, foreignRelease.StatusCode);
        Assert.Equal(auditCount + 1, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.access_denial"));

        using var historyResponse = await admin.GetAsync(historyPath);
        await _management.AssertMatchesAsync(historyResponse);
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        var history = await ManagementSession.JsonAsync(historyResponse);
        Assert.Equal(trace, history.GetProperty("traceId").GetString());
        var progress = history.GetProperty("progress");
        Assert.Equal(2, progress.GetProperty("count").GetInt32());
        Assert.Equal(firstProgressAt, progress.GetProperty("firstAt").GetDateTimeOffset());
        Assert.Equal(lastProgressAt, progress.GetProperty("lastAt").GetDateTimeOffset());
        Assert.Equal(70, progress.GetProperty("lastPercent").GetInt32());
        Assert.Equal(["claimed", "upload-started", "upload-completed", "outcome"], history.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        var rejections = history.GetProperty("rejections").EnumerateArray().ToDictionary(e => e.GetProperty("errorType").GetString()!);
        var conflicts = rejections["https://herberger.app/problems/conflict"];
        Assert.Equal(releaseError == "https://herberger.app/problems/conflict" ? 3 : 2, conflicts.GetProperty("count").GetInt32());
        Assert.Equal(firstRejectionAt, conflicts.GetProperty("firstAt").GetDateTimeOffset());
        Assert.Equal(lastRejectionAt, conflicts.GetProperty("lastAt").GetDateTimeOffset());
        Assert.DoesNotContain("https://herberger.app/problems/not-found", rejections.Keys);
        Assert.True(rejections.ContainsKey(releaseError!));

        using var firstPageResponse = await admin.GetAsync($"{historyPath}?limit=2");
        await _management.AssertMatchesAsync(firstPageResponse);
        var firstPage = await ManagementSession.JsonAsync(firstPageResponse);
        Assert.Equal(["claimed", "upload-started"], firstPage.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        var nextCursor = firstPage.GetProperty("nextCursor").GetString();
        Assert.NotNull(nextCursor);
        using var lastPageResponse = await admin.GetAsync($"{historyPath}?limit=2&cursor={Uri.EscapeDataString(nextCursor)}");
        await _management.AssertMatchesAsync(lastPageResponse);
        var lastPage = await ManagementSession.JsonAsync(lastPageResponse);
        Assert.Equal(["upload-completed", "outcome"], lastPage.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        Assert.Null(lastPage.GetProperty("nextCursor").GetString());

        var (retry, _) = await manager.ClaimAsync(jobId);
        factory.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, await factory.Services.GetRequiredService<JobCoordinator>().ExpireStaleClaimsAsync(TestContext.Current.CancellationToken));
        using var expiredHistory = await admin.GetAsync($"/job-attempts/{retry}/history");
        await _management.AssertMatchesAsync(expiredHistory);
        Assert.Equal(["claimed", "expired"], (await ManagementSession.JsonAsync(expiredHistory)).GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));

        Task<HttpResponseMessage> StartLogAsync(int sizeBytes) => job.SendAsync(
            HttpMethod.Post, "/job/artifacts/uploads", new { kind = "job-log", fileName = "job.log", contentType = "text/plain; charset=utf-8", sizeBytes });
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(
        postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
}
