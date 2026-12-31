using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
        var content = Enumerable.Range(0, 10_000).Select(i => (byte)(i % 251)).ToArray();
        var club = await StaffSeed.ClubAsync(factory, content);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [9, 9, 9]);
        var (_, jobA) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (_, jobB) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var claim = await ManagementSession.JsonAsync(await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobA}/claims"));
        var credentialA = claim.GetProperty("jobCredential").GetString()!;
        var (_, credentialB) = await manager.ClaimAsync(jobB);
        using var a = StaffSession.For(factory, credentialA);
        using var b = StaffSession.For(factory, credentialB);

        var descriptor = await a.GetAsync("/job");
        await _contract.AssertMatchesAsync(descriptor);
        var job = await ManagementSession.JsonAsync(descriptor);
        Assert.Equal(jobA, job.GetProperty("jobId").GetGuid());
        Assert.Equal(claim.GetProperty("traceId").GetString(), job.GetProperty("traceId").GetString());
        Assert.Equal(1, job.GetProperty("attemptNumber").GetInt32());
        var input = Assert.Single(job.GetProperty("inputs").EnumerateArray());
        Assert.Equal(club.VideoId, input.GetProperty("inputId").GetGuid());
        Assert.Equal(content.LongLength, input.GetProperty("sizeBytes").GetInt64());
        Assert.DoesNotContain("media/", await descriptor.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var read = await a.GetAsync($"/job/inputs/{club.VideoId}");
        await _contract.AssertMatchesAsync(read);
        Assert.Equal(content, await read.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"{StaffSession.Prefix}/job/inputs/{club.VideoId}");
        rangeRequest.Headers.Range = new RangeHeaderValue(100, 199);
        var range = await a.Client.SendAsync(rangeRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(content[100..200], await range.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var head = await a.SendAsync(HttpMethod.Head, $"/job/inputs/{club.VideoId}");
        await _contract.AssertMatchesAsync(head);
        Assert.Equal(read.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var otherInput = await a.GetAsync($"/job/inputs/{otherVideo.Id}");
        await _contract.AssertMatchesAsync(otherInput);
        Assert.Equal(HttpStatusCode.NotFound, otherInput.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.SendAsync(HttpMethod.Head, $"/job/inputs/{otherVideo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/job/inputs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync($"/job/inputs/{otherVideo.Id}")).StatusCode);

        foreach (var path in new[] { StaffSession.Prefix + "/manager/me", StaffSession.Prefix + "/manager/jobs/available", ClientSession.Prefix + "/me", ManagementSession.Prefix + "/me" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.Client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
        }

        using var managerOnJob = StaffSession.For(factory, registration.Secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await managerOnJob.GetAsync("/job")).StatusCode);

        var progress = await a.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 40 });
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

        var repeated = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" });
        await _contract.AssertMatchesAsync(repeated);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(stored, await repeated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobA", new { jobA }));
    }

    [Fact]
    public async Task Withdrawal_allows_only_replay_of_a_previously_stored_outcome()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var other = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [2]);
        var (reportedAnalysis, reportedJob) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (openAnalysis, openJob) = await StaffSeed.JobAsync(factory, other.Id, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        using var reported = StaffSession.For(factory, (await manager.ClaimAsync(reportedJob)).Credential);
        using var open = StaffSession.For(factory, (await manager.ClaimAsync(openJob)).Credential);
        var report = new { result = "failed" };
        using var original = await reported.SendAsync(HttpMethod.Post, "/job/outcome", report);
        await _contract.AssertMatchesAsync(original);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);

        await Seed.ExecuteAsync(factory, "UPDATE app.analysis SET stage = 'withdrawn' WHERE id IN (@reportedAnalysis, @openAnalysis)", new { reportedAnalysis, openAnalysis });

        using var replay = await reported.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" });
        await _contract.AssertMatchesAsync(replay);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(await original.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, (await reported.GetAsync("/job")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await open.GetAsync("/job")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await open.SendAsync(HttpMethod.Post, "/job/outcome", report)).StatusCode);
    }

    [Fact]
    public async Task A_descriptor_dependency_outage_does_not_end_the_claim()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        var key = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @VideoId", new { club.VideoId });
        await factory.Services.GetRequiredService<ObjectStore>().DeleteAsync(key, TestContext.Current.CancellationToken);

        using var unavailable = await job.GetAsync("/job");
        await _contract.AssertMatchesAsync(unavailable);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.True(unavailable.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt WHERE id = @attemptId AND ended_at IS NULL", new { attemptId }));
        Assert.Equal(HttpStatusCode.OK, (await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 10 })).StatusCode);
    }

    [Fact]
    public async Task Staff_calls_log_the_attempt_trace_even_if_the_caller_omits_or_changes_it()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var claim = await ManagementSession.JsonAsync(await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims"));
        var traceId = claim.GetProperty("traceId").GetString();
        var credential = claim.GetProperty("jobCredential").GetString();
        using var logs = new AttemptLogs();
        await using var capture = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        using var client = capture.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);

        foreach (var traceparent in new[] { null, "00-11111111111111111111111111111111-2222222222222222-01" })
        {
            logs.TraceIds.Clear();
            using var request = new HttpRequestMessage(HttpMethod.Get, StaffSession.Prefix + "/job");
            if (traceparent is not null)
            {
                request.Headers.Add("traceparent", traceparent);
            }

            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            await _contract.AssertMatchesAsync(response);
            Assert.Equal(traceId, (await ManagementSession.JsonAsync(response)).GetProperty("traceId").GetString());
            Assert.NotEmpty(logs.TraceIds);
            Assert.All(logs.TraceIds, logged => Assert.Equal(traceId, logged));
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

    private sealed class AttemptLogs : ILoggerProvider
    {
        public ConcurrentQueue<string?> TraceIds { get; } = new();

        public ILogger CreateLogger(string categoryName) => new AttemptLogger(TraceIds, categoryName);

        public void Dispose()
        {
        }

        private sealed class AttemptLogger(ConcurrentQueue<string?> traceIds, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => category.StartsWith("Herberger.Platform.Api.Staff", StringComparison.Ordinal);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    traceIds.Enqueue(Activity.Current?.TraceId.ToHexString());
                }
            }
        }
    }
}
