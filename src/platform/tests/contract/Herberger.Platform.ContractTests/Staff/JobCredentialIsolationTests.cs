using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Amazon.Runtime;
using Herberger.Platform.Api.Staff;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Processing.Jobs;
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

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(false, HttpStatusCode.RequestTimeout, false)]
    [InlineData(false, HttpStatusCode.TooManyRequests, false)]
    [InlineData(false, HttpStatusCode.InternalServerError, true)]
    public async Task Job_descriptor_can_be_retried_on_the_same_claim_after_storage_recovers(
        bool stalled, HttpStatusCode? storageError, bool fallbackException)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var original = await CreateAsync();
        static bool IsPlaybackMetadata(HttpRequestMessage request) =>
            request.Method == HttpMethod.Head && request.RequestUri?.AbsolutePath.EndsWith("/playback.mp4", StringComparison.Ordinal) == true;
        var pause = new StorageRequestPause(IsPlaybackMetadata, afterResponse: true);
        var failure = storageError is { } status
            ? new StorageRequestFailure(IsPlaybackMetadata, status,
                exception: fallbackException ? StorageRequestFailure.PrivatePathFailure : null) : null;
        var missing = !stalled && failure is null;
        var logger = new JobDescriptorLogger();
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(original.Dependencies,
            configureServices: services =>
            {
                services.AddSingleton<HttpClientFactory>(failure is null ? pause : failure);
                services.AddLogging(logging => logging.AddProvider(logger));
                DiagnosticLogs.Capture(services, logs);
            });
        byte[] content = [1, 2, 3, 4];
        var club = await StaffSeed.ClubAsync(factory, content);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        var store = await MediaSeed.StoreAsync(factory);
        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @VideoId", new { club.VideoId });
        if (missing)
        {
            await store.DeleteAsync(playbackKey, ct);
        }

        using var denied = await manager.GetAsync("/job");
        await _contract.AssertMatchesAsync(denied);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal("https://herberger.app/problems/unauthenticated", await ManagementSession.ProblemTypeAsync(denied));
        Assert.Empty(logger.Entries);

        if (stalled)
        {
            pause.Arm();
        }

        failure?.FailRequests();
        var request = job.GetAsync("/job");
        if (stalled)
        {
            await pause.Paused.WaitAsync(TimeSpan.FromSeconds(15), ct);
            factory.Time.Advance(TimeSpan.FromSeconds(5));
        }

        using var unavailable = await request.WaitAsync(TimeSpan.FromSeconds(15), ct);
        await _contract.AssertMatchesAsync(unavailable);
        Assert.Equal(fallbackException ? HttpStatusCode.InternalServerError : HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(fallbackException ? "https://herberger.app/problems/unexpected" : "https://herberger.app/problems/dependency-unavailable",
            await ManagementSession.ProblemTypeAsync(unavailable));
        Assert.Equal(fallbackException ? null : TimeSpan.FromSeconds(5), unavailable.Headers.RetryAfter?.Delta);
        Assert.DoesNotContain(playbackKey, await unavailable.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        if (fallbackException)
        {
            Assert.Contains(logs.Entries, error => error.Contains("Job input metadata lookup failed: IOException", StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Entries, error => error.Contains(playbackKey, StringComparison.Ordinal)
                || error.Contains("Private storage failure at", StringComparison.Ordinal));
        }

        if (missing || stalled)
        {
            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal(stalled
                ? "Staff job descriptor is unavailable: object-store metadata lookup exceeded its deadline"
                : "Staff job descriptor is unavailable: job input metadata is missing", entry.Message);
            Assert.Null(entry.Error);
        }
        else
        {
            Assert.Empty(logger.Entries);
        }

        failure?.RestoreRequests();
        if (missing)
        {
            using var restored = new MemoryStream(content);
            await store.PutAsync(playbackKey, restored, "video/mp4", ct);
        }

        using var recovered = await job.GetAsync("/job");
        await _contract.AssertMatchesAsync(recovered);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var descriptor = await ManagementSession.JsonAsync(recovered);
        Assert.Equal(jobId, descriptor.GetProperty("jobId").GetGuid());
        Assert.Equal(1, descriptor.GetProperty("attemptNumber").GetInt32());
        var input = Assert.Single(descriptor.GetProperty("inputs").EnumerateArray());
        Assert.Equal(club.VideoId, input.GetProperty("inputId").GetGuid());
        Assert.Equal(content.LongLength, input.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(missing || stalled ? 1 : 0, logger.Entries.Count);
    }

    private sealed class JobDescriptorLogger : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(JobEndpoints).FullName ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception), exception));
        public void Dispose() { }
    }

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
        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"{StaffSession.Prefix}/job/inputs/{club.VideoId}");
        rangeRequest.Headers.Range = new RangeHeaderValue(100, 199);
        var range = await a.Client.SendAsync(rangeRequest, TestContext.Current.CancellationToken);
        await _contract.AssertMatchesAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(content[100..200], await range.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var inputPath = $"{StaffSession.Prefix}/job/inputs/{club.VideoId}";
        await MediaHeadContract.AssertReadableAsync(_contract, a.Client, inputPath, content.LongLength);
        var store = await MediaSeed.StoreAsync(factory);
        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @VideoId", new { club.VideoId });
        await store.DeleteAsync(playbackKey, TestContext.Current.CancellationToken);
        await MediaHeadContract.AssertUnavailableAsync(_contract, a.Client, inputPath);
        using var restored = new MemoryStream(content);
        await store.PutAsync(playbackKey, restored, "video/mp4", TestContext.Current.CancellationToken);

        var otherInput = await a.GetAsync($"/job/inputs/{otherVideo.Id}");
        await _contract.AssertMatchesAsync(otherInput);
        Assert.Equal(HttpStatusCode.NotFound, otherInput.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/job/inputs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync($"/job/inputs/{otherVideo.Id}")).StatusCode);
        using var foreignHead = await a.SendAsync(HttpMethod.Head, $"/job/inputs/{otherVideo.Id}");
        await _contract.AssertMatchesAsync(foreignHead);
        Assert.Equal(HttpStatusCode.NotFound, foreignHead.StatusCode);
        using var managerHead = await manager.SendAsync(HttpMethod.Head, $"/job/inputs/{club.VideoId}");
        await _contract.AssertMatchesAsync(managerHead);
        Assert.Equal(HttpStatusCode.Unauthorized, managerHead.StatusCode);

        foreach (var path in new[] { StaffSession.Prefix + "/manager/me", StaffSession.Prefix + "/manager/jobs/available", ClientSession.Prefix + "/me", ManagementSession.Prefix + "/me" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.Client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
        }

        using var managerOnJob = StaffSession.For(factory, registration.Secret);
        using var deniedDescriptor = await managerOnJob.GetAsync("/job");
        Assert.Equal(HttpStatusCode.Unauthorized, deniedDescriptor.StatusCode);
        await _contract.AssertMatchesAsync(deniedDescriptor);
        Assert.Equal("The Platform could not authorize this job request. Stop this attempt and let the Staff Manager obtain a new claim.",
            (await ManagementSession.JsonAsync(deniedDescriptor)).GetProperty("detail").GetString());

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
        var validation = await ManagementSession.JsonAsync(wrongKind);
        var kindError = Assert.Single(validation.GetProperty("errors").EnumerateObject());
        Assert.Equal("kind", kindError.Name);
        Assert.Equal("This job produces detection-results. Set kind to detection-results and try again.",
            Assert.Single(kindError.Value.EnumerateArray()).GetString());
        var uploadA = await a.UploadArtifactAsync("detection-results", [1, 2, 3, 4]);
        var uploadB = await b.UploadArtifactAsync("detection-results", [5, 6]);
        var progressA = await a.GetAsync($"/job/artifacts/uploads/{uploadA}");
        await _contract.AssertMatchesAsync(progressA);
        Assert.Equal(HttpStatusCode.OK, progressA.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/job/artifacts/uploads/{uploadB}")).StatusCode);

        var foreign = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadB } });
        await _contract.AssertMatchesAsync(foreign);
        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);

        var outcome = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadA } });
        await _contract.AssertMatchesAsync(outcome);
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        var stored = await outcome.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobA", new { jobA }));

        foreach (var ended in new[]
        {
            await a.GetAsync("/job"),
            await a.GetAsync($"/job/inputs/{club.VideoId}"),
            await a.GetAsync($"/job/artifacts/uploads/{uploadA}"),
            await a.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 50 }),
        })
        {
            await _contract.AssertMatchesAsync(ended);
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        }

        factory.Time.Advance(TimeSpan.FromMinutes(5));
        var repeated = await a.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "changed my mind" });
        await _contract.AssertMatchesAsync(repeated);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(stored, await repeated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobA", new { jobA }));
    }

    [Theory]
    [InlineData("progress")]
    [InlineData("outcome")]
    public async Task Claim_cannot_be_renewed_or_settled_if_it_expires_while_waiting_to_write(string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, club.Administrator.Id)).Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transaction = factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
        {
            await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, ct);
            locked.SetResult();
            await unblock.Task.WaitAsync(ct);
        }, ct);
        Task<HttpResponseMessage> response;
        try
        {
            await locked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            factory.Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
            var payload = operation == "progress" ? (object)new { percent = 50 } : new { result = "failed", failureReason = "synthetic test" };
            response = job.SendAsync(HttpMethod.Post, $"/job/{operation}", payload);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!await Seed.QueryAsync<bool>(factory,
                """
                SELECT EXISTS (
                    SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'
                    AND (query LIKE '%SELECT 1 FROM app.job_attempt%' OR query LIKE '%UPDATE app.job_attempt%')
                )
                """))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }

            factory.Time.Advance(TimeSpan.FromSeconds(1));
        }
        finally
        {
            unblock.TrySetResult();
            await transaction;
        }

        using var denied = await response;
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await _contract.AssertMatchesAsync(denied);
        Assert.Equal("The Platform could not authorize this job request. Stop this attempt and let the Staff Manager obtain a new claim.",
            (await ManagementSession.JsonAsync(denied)).GetProperty("detail").GetString());
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial
            WHERE caller_kind = 'job' AND caller_id = @attemptId AND operation = @route AND reason = 'unauthenticated'
            """, new { attemptId, route = $"POST {StaffSession.Prefix}/job/{operation}" }));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT last_progress_at IS NULL AND outcome_payload IS NULL AND ended_at IS NULL FROM app.job_attempt WHERE id = @attemptId",
            new { attemptId }));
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
