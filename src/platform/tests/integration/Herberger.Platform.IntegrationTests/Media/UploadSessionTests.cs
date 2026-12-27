using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using Amazon.Runtime;
using Amazon.Runtime.Internal.Util;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Matches;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Workflows;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkflowCore.Models;

namespace Herberger.Platform.IntegrationTests.Media;

/// <summary>Resumable video uploads through the Client API (research R5; FR-019 and its edge cases).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class UploadSessionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const long PartSize = UploadSessionService.MinPartSize;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Parts_reach_storage_before_the_caller_finishes_and_can_be_retried(bool staff)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        var transport = new PartWriteObserver();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" },
            services => services.AddSingleton<HttpClientFactory>(transport));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var client = await ClientSession.SignInAsync(factory, coach);
        using var driver = new UploadDriver((client, matchId));
        HttpClient caller = client.Client;
        var path = $"{ClientSession.Prefix}/matches/{matchId}/videos/uploads";
        if (staff)
        {
            var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
            var (_, job) = await StaffSeed.JobAsync(factory, video.Id, coach.Id);
            using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, administrator.Id)).Secret);
            var (_, credential) = await manager.ClaimAsync(job);
            var session = StaffSession.For(factory, credential);
            driver.UseStaff(session);
            caller = session.Client;
            path = $"{StaffSession.Prefix}/job/artifacts/uploads";
        }

        using var created = await driver.CreateAsync("streamed");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var body = new Pipe();
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{path}/{uploadId}/parts/1")
        {
            Content = new StreamContent(body.Reader.AsStream()),
        };
        request.Content.Headers.ContentLength = 2;
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var sending = caller.SendAsync(request, interrupted.Token);
        try
        {
            await body.Writer.WriteAsync("{"u8.ToArray(), ct);
            await transport.FirstByte.WaitAsync(TimeSpan.FromSeconds(15), ct);
            Assert.False(sending.IsCompleted);
            await interrupted.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        }
        finally
        {
            await interrupted.CancelAsync();
            await body.Writer.CompleteAsync();
        }

        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.upload_part WHERE upload_session_id = @uploadId)", new { uploadId }));
        using var retried = await driver.PutPartAsync(uploadId, "[]"u8.ToArray());
        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
        using var completed = await driver.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        Assert.Equal(staff ? HttpStatusCode.OK : HttpStatusCode.Accepted, completed.StatusCode);
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        Assert.Equal("[]"u8.ToArray(), await ReadObjectAsync(factory, key));
    }

    [Fact]
    public async Task Interrupted_upload_resumes_replaced_parts_win_and_completion_is_idempotent()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var first = Bytes(PartSize, 1);
        var staleSecond = Bytes(100, 2);
        var second = Bytes(100, 3);

        var created = await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = PartSize + 100, contentType = "video/x-matroska" }));
        var uploadId = created.GetProperty("uploadId").GetGuid();
        Assert.Equal(PartSize, created.GetProperty("partSizeBytes").GetInt64());
        Assert.Equal(2, created.GetProperty("partCount").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 2, staleSecond)).StatusCode);
        var tooEarly = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);

        // The Client restarts and asks which parts arrived.
        var progress = await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos/uploads/{uploadId}"));
        Assert.Equal([2], progress.GetProperty("receivedParts").EnumerateArray().Select(p => p.GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutPartAsync(matchId, uploadId, 1, Bytes(10, 4))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, first)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 2, second)).StatusCode);

        var completed = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
        var again = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");

        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        Assert.Equal(videoId, (await ManagementSession.JsonAsync(again)).GetProperty("videoId").GetGuid());
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
        Assert.Equal("pending", await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        using var alreadyCompleted = await client.PutPartAsync(matchId, uploadId, 2, second);
        Assert.Equal(HttpStatusCode.Conflict, alreadyCompleted.StatusCode);
        Assert.Contains("Nothing more needs to be sent", (await ManagementSession.JsonAsync(alreadyCompleted)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        using var missing = await client.GetAsync($"/matches/{matchId}/videos/uploads/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Check the address", (await ManagementSession.JsonAsync(missing)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        var stored = await ReadObjectAsync(factory, sourceKey);
        Assert.Equal(first.Concat(second), stored);
    }

    [Fact]
    public async Task Replacement_accepted_by_storage_but_not_recorded_can_be_resent_before_completion()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var first = Bytes(PartSize, 1);
        var replacement = Bytes(100, 3);
        var path = $"/matches/{matchId}/videos/uploads";
        using var created = await client.SendAsync(HttpMethod.Post, path,
            new { fileName = "game.mkv", sizeBytes = PartSize + 100, contentType = "video/x-matroska" });
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, first)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 2, Bytes(100, 2))).StatusCode);

        await Seed.ExecuteAsync(factory, """
            CREATE FUNCTION app.fail_part_replacement() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Synthetic failure recording the replacement'; END;
            $$;
            CREATE TRIGGER fail_part_replacement BEFORE UPDATE ON app.upload_part
                FOR EACH ROW EXECUTE FUNCTION app.fail_part_replacement();
            """);
        using var interrupted = await client.PutPartAsync(matchId, uploadId, 2, replacement);
        Assert.Equal(HttpStatusCode.InternalServerError, interrupted.StatusCode);

        using var conflict = await client.SendAsync(HttpMethod.Post, $"{path}/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("Parts 2 no longer match the recorded upload. Resend them, then complete the upload again.",
            (await ManagementSession.JsonAsync(conflict)).GetProperty("detail").GetString());
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));

        await Seed.ExecuteAsync(factory, "DROP TRIGGER fail_part_replacement ON app.upload_part;");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 2, replacement)).StatusCode);
        using var completed = await client.SendAsync(HttpMethod.Post, $"{path}/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        Assert.Equal(first.Concat(replacement), await ReadObjectAsync(factory, sourceKey));
    }

    [Fact]
    public async Task Sessions_inactive_for_24_hours_are_aborted()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var stale = (await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "old.mkv", sizeBytes = 10L, contentType = "video/x-matroska" })))
            .GetProperty("uploadId").GetGuid();
        await client.PutPartAsync(matchId, stale, 1, Bytes(10, 1));

        // Access tokens last an hour, so the Client signs in again after the clock moves on.
        factory.Time.Advance(TimeSpan.FromHours(23));
        using var later = await ClientSession.SignInAsync(factory, coach);
        var fresh = (await ManagementSession.JsonAsync(await later.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "new.mkv", sizeBytes = 10L, contentType = "video/x-matroska" })))
            .GetProperty("uploadId").GetGuid();
        factory.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));

        var aborted = await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(TestContext.Current.CancellationToken);

        // Advancing the clock also ticks the background sweep, which may have aborted the session first.
        Assert.InRange(aborted, 0, 1);
        Assert.Equal("aborted", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @stale", new { stale }));
        Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @fresh", new { fresh }));
        using var latest = await ClientSession.SignInAsync(factory, coach);
        var late = await latest.PutPartAsync(matchId, stale, 1, Bytes(10, 1));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Contains("24 hours", (await ManagementSession.JsonAsync(late)).GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1000", 1000L, "1,000 bytes")]
    [InlineData("671088640001", 671_088_640_000L, "671,088,640,000 bytes")]
    public async Task Video_uploads_over_the_effective_limit_get_an_actionable_413(string configuredLimit, long effectiveLimit, string displayLimit)
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Media:MaxSizeBytes"] = configuredLimit });
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;

        using var tooLarge = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = effectiveLimit + 1, contentType = "video/x-matroska" });
        using var atLimit = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = effectiveLimit, contentType = "video/x-matroska" });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(tooLarge);
        var problem = await ManagementSession.JsonAsync(tooLarge);
        Assert.Equal("https://herberger.app/problems/too-large", problem.GetProperty("type").GetString());
        var detail = problem.GetProperty("detail").GetString();
        Assert.Contains($"limit of {displayLimit}.", detail, StringComparison.Ordinal);
        Assert.Contains("Split the video into smaller files and upload them separately.", detail, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
    }

    [Fact]
    public async Task Completion_with_the_object_store_stopped_returns_a_retryable_503_and_creates_no_video()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() });
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var content = Bytes(10, 1);
        var uploadId = (await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 10L, contentType = "video/x-matroska" })))
            .GetProperty("uploadId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, content)).StatusCode);

        await relay.StopAsync();
        var completed = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, completed.StatusCode);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(completed));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
        Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Lost_multipart_upload_requires_a_fresh_session_and_cannot_publish_results(bool staff, bool partRecorded)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false"));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var driver = new UploadDriver((await ClientSession.SignInAsync(factory, coach), matchId));
        StaffSession? job = null;
        var analysis = new AnalysisData();
        if (staff)
        {
            var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
            (analysis.AnalysisId, analysis.JobId) = await StaffSeed.JobAsync(factory, video.Id, coach.Id);
            using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, administrator.Id)).Secret);
            job = StaffSession.For(factory, (await manager.ClaimAsync(analysis.JobId)).Credential);
            driver.UseStaff(job);
        }

        using var created = await driver.CreateAsync("stale");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var stale = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        if (partRecorded)
        {
            using var part = await driver.PutPartAsync(stale, "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        }

        var store = factory.Services.GetRequiredService<ObjectStore>();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @stale", new { stale });
        var multipart = await Seed.QueryAsync<string>(factory, "SELECT s3_upload_id FROM app.upload_session WHERE id = @stale", new { stale });
        Assert.True(await MultipartExistsAsync(factory.Dependencies, key, ct));
        await store.AbortMultipartUploadAsync(key, multipart, ct);
        Assert.False(await MultipartExistsAsync(factory.Dependencies, key, ct));

        using var completionConflict = await driver.SendAsync(HttpMethod.Post, $"/{stale}/complete");
        using var partConflict = await driver.PutPartAsync(stale, "{}"u8.ToArray());
        foreach (var response in new[] { completionConflict, partConflict })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            await (staff ? ResponseSchemaValidator.Staff : ResponseSchemaValidator.Client).AssertMatchesAsync(response);
            Assert.Equal("https://herberger.app/problems/conflict", await ManagementSession.ProblemTypeAsync(response));
            Assert.Contains("Start a new upload.", (await ManagementSession.JsonAsync(response)).GetProperty("detail").GetString(),
                StringComparison.Ordinal);
        }

        if (job is not null)
        {
            using var rejected = await job.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "succeeded", artifactUploadIds = new[] { stale } });
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        }

        var fresh = await driver.UploadAsync();
        Assert.NotEqual(stale, fresh);
        using var completed = await driver.SendAsync(HttpMethod.Post, $"/{fresh}/complete");
        if (job is not null)
        {
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
            using var reported = await job.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "succeeded", artifactUploadIds = new[] { fresh } });
            Assert.Equal(HttpStatusCode.OK, reported.StatusCode);

            // This fixture disables the workflow host; settlement publishes the artifact from the stored outcome.
            var settlement = factory.Services.GetRequiredService<SettleJobStep>();
            settlement.Data = analysis;
            await settlement.RunAsync(new StepExecutionContext());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        }

        var freshKey = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @fresh", new { fresh });
        Assert.Equal("{}"u8.ToArray(), await ReadObjectAsync(factory, freshKey));
        Assert.False(await PublishedAsync(key));
        Assert.True(await PublishedAsync(freshKey));

        Task<bool> PublishedAsync(string target) => Seed.QueryAsync<bool>(factory,
            "SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @target UNION ALL SELECT 1 FROM app.artifact WHERE object_key = @target)",
            new { target });
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "object-store access rejected (HTTP 401)")]
    [InlineData(HttpStatusCode.Forbidden, "object-store access rejected (HTTP 403)")]
    [InlineData(HttpStatusCode.RequestTimeout, "object-store HTTP 408")]
    [InlineData(HttpStatusCode.TooManyRequests, "object-store HTTP 429")]
    [InlineData(HttpStatusCode.NotFound, "configured object-store bucket not found", "NoSuchBucket")]
    public async Task Terminal_storage_response_leaves_part_unrecorded_and_upload_retryable(
        HttpStatusCode status, string diagnostic, string? errorCode = null)
    {
        await using var provisioned = await CreateAsync();
        var failure = new StorageRequestFailure(request =>
            request.Method == HttpMethod.Put && request.RequestUri?.Query.Contains("partNumber=", StringComparison.Ordinal) == true,
            status, errorCode);
        var logger = new DependencyFailureLogger();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                services.AddSingleton<ILogger<DependencyFailureHandler>>(logger);
            });
        using var client = factory.CreateClient();
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var upload = new UploadDriver(await CoachWithMatchAsync(factory));
        using var created = await upload.CreateAsync("retry");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var content = "{}"u8.ToArray();

        failure.FailRequests();
        using var unavailable = await upload.PutPartAsync(uploadId, content);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), unavailable.Headers.RetryAfter?.Delta);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(unavailable));
        Assert.Equal(($"A Platform request hit a dependency outage: Multipart part write: {diagnostic}", (Exception?)null),
            Assert.Single(logger.Entries));
        Assert.False(await Seed.QueryAsync<bool>(factory,
            "SELECT EXISTS (SELECT 1 FROM app.upload_part WHERE upload_session_id = @uploadId)", new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));

        failure.RestoreRequests();
        using var retried = await upload.PutPartAsync(uploadId, content);
        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
        using var completed = await upload.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var key = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video");
        Assert.Equal(content, await ReadObjectAsync(factory, key));
    }

    [Fact]
    public async Task Missing_bucket_during_metadata_reconciliation_does_not_lose_an_assembled_upload()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        var failure = new StorageRequestFailure(request => request.Method == HttpMethod.Head
            || (request.Method == HttpMethod.Get && request.RequestUri?.Query.TrimEnd('=') == "?location"), HttpStatusCode.NotFound);
        var logger = new DependencyFailureLogger();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                services.AddSingleton<ILogger<DependencyFailureHandler>>(logger);
            });
        using var client = factory.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using var upload = new UploadDriver(await CoachWithMatchAsync(factory));
        var uploadId = await upload.UploadAsync();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var multipartId = await Seed.QueryAsync<string>(factory, "SELECT s3_upload_id FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var etag = await Seed.QueryAsync<string>(factory, "SELECT etag FROM app.upload_part WHERE upload_session_id = @uploadId", new { uploadId });
        await factory.Services.GetRequiredService<ObjectStore>().CompleteMultipartUploadAsync(key, multipartId, [new UploadedPart(1, etag)], ct);

        failure.FailRequests();
        using var unavailable = await upload.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), unavailable.Headers.RetryAfter?.Delta);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(unavailable));
        Assert.Equal(("A Platform request hit a dependency outage: Multipart completion reconciliation: configured object-store bucket not found",
                (Exception?)null),
            Assert.Single(logger.Entries));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT status = 'open' AND result_id IS NULL FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));

        failure.RestoreRequests();
        using var completed = await upload.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        Assert.Equal("{}"u8.ToArray(), await ReadObjectAsync(factory, key));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video WHERE source_key = @key", new { key }));
    }

    private sealed class DependencyFailureLogger : ILogger<DependencyFailureHandler>
    {
        public List<(string Message, Exception? Error)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((formatter(state, exception), exception));
    }

    [Theory]
    [InlineData("create", "Multipart creation")]
    [InlineData("part", "Multipart part write")]
    [InlineData("reconcile", "Multipart completion reconciliation")]
    public async Task Unexpected_multipart_failure_has_only_safe_framework_diagnostics(string stage, string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        const string unsafeCode = "PrivateStorageErrorCode";
        var failure = new StorageRequestFailure(request => stage switch
        {
            "create" => request.Method == HttpMethod.Post && request.RequestUri?.Query.Contains("uploads", StringComparison.Ordinal) == true,
            "part" => request.Method == HttpMethod.Put && request.RequestUri?.Query.Contains("partNumber=", StringComparison.Ordinal) == true,
            _ => request.Method == HttpMethod.Get && request.RequestUri?.Query.Contains("uploadId=", StringComparison.Ordinal) == true,
        }, HttpStatusCode.BadRequest, unsafeCode, includeObjectPath: true);
        using var logs = DiagnosticLogs.Create();
        await using var provisioned = await CreateAsync();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                DiagnosticLogs.Capture(services, logs);
            });
        using var upload = new UploadDriver(await CoachWithMatchAsync(factory));
        var id = stage == "reconcile" ? await upload.UploadAsync() : Guid.Empty;
        if (stage == "part")
        {
            using var created = await upload.CreateAsync("private");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        }

        failure.FailRequests();
        using var failed = await (stage switch
        {
            "create" => upload.CreateAsync("private"),
            "part" => upload.PutPartAsync(id, "{}"u8.ToArray()),
            _ => upload.SendAsync(HttpMethod.Post, $"/{id}/complete"),
        });
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Null(failed.Headers.RetryAfter);
        var key = await Seed.QueryAsync<string>(factory, stage == "create"
            ? "SELECT target_key FROM app.upload_creation"
            : "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        Assert.DoesNotContain(key, await failed.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        Assert.Contains(logs.Entries, entry => entry.Contains($"{operation} failed: object-store HTTP 400", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains(unsafeCode, StringComparison.Ordinal) || entry.Contains("private storage diagnostic", StringComparison.Ordinal));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));

        failure.RestoreRequests();
        if (stage == "create")
        {
            id = await upload.UploadAsync();
        }
        else if (stage == "part")
        {
            using var retried = await upload.PutPartAsync(id, "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
        }

        using var completed = await upload.SendAsync(HttpMethod.Post, $"/{id}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
    }

    [Theory]
    [InlineData(false, "initiate")]
    [InlineData(true, "initiate")]
    [InlineData(false, "list")]
    [InlineData(true, "list")]
    [InlineData(false, "complete")]
    [InlineData(true, "complete")]
    [InlineData(false, "part")]
    [InlineData(true, "part")]
    public async Task Multipart_storage_deadline_returns_retryable_503_and_preserves_recovery(bool staff, string stage)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        var fault = new StorageRequestPause(request =>
        {
            var query = request.RequestUri?.Query;
            return stage switch
            {
                "initiate" => request.Method == HttpMethod.Post && query?.Contains("uploads", StringComparison.Ordinal) == true,
                "list" => request.Method == HttpMethod.Get && query?.Contains("uploadId=", StringComparison.Ordinal) == true,
                "complete" => request.Method == HttpMethod.Post && query?.Contains("uploadId=", StringComparison.Ordinal) == true,
                "part" => request.Method == HttpMethod.Put && query?.Contains("partNumber=", StringComparison.Ordinal) == true,
                _ => throw new InvalidOperationException($"Unknown multipart stage: {stage}"),
            };
        }, afterResponse: true);
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" },
            services => services.AddSingleton<HttpClientFactory>(fault));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var driver = new UploadDriver((await ClientSession.SignInAsync(factory, coach), matchId));
        if (staff)
        {
            var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
            var (_, jobId) = await StaffSeed.JobAsync(factory, video.Id, coach.Id);
            using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, administrator.Id)).Secret);
            var (_, credential) = await manager.ClaimAsync(jobId);
            driver.UseStaff(StaffSession.For(factory, credential));
        }

        var uploadId = stage == "initiate" ? Guid.Empty : await driver.UploadAsync();
        fault.Arm();
        var replacement = "[]"u8.ToArray();
        var request = stage switch
        {
            "initiate" => driver.CreateAsync("unconfirmed"),
            "part" => driver.PutPartAsync(uploadId, replacement),
            _ => driver.SendAsync(HttpMethod.Post, $"/{uploadId}/complete"),
        };
        await fault.Paused.WaitAsync(TimeSpan.FromSeconds(15), ct);
        factory.Time.Advance(TimeSpan.FromMinutes(2));
        using var unavailable = await request.WaitAsync(TimeSpan.FromSeconds(15), ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), unavailable.Headers.RetryAfter?.Delta);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(unavailable));

        if (stage == "initiate")
        {
            Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.upload_session"));
            var orphanKey = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_creation");
            Assert.True(await MultipartExistsAsync(factory.Dependencies, orphanKey, ct));
            factory.Time.Advance(UploadSessionService.CreationCleanupDelay);
            await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
            Assert.False(await MultipartExistsAsync(factory.Dependencies, orphanKey, ct));
            return;
        }

        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory,
            "SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @key UNION ALL SELECT 1 FROM app.artifact WHERE object_key = @key)",
            new { key }));
        Assert.Equal(stage != "complete", await MultipartExistsAsync(factory.Dependencies, key, ct));
        if (stage == "complete")
        {
            Assert.Equal("{}"u8.ToArray(), await ReadObjectAsync(factory, key));
            using var assembled = await driver.PutPartAsync(uploadId, replacement);
            Assert.Equal(HttpStatusCode.Conflict, assembled.StatusCode);
            Assert.Contains("Complete this upload without sending more parts.",
                (await ManagementSession.JsonAsync(assembled)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        if (stage == "part")
        {
            using var conflict = await driver.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal("Parts 1 no longer match the recorded upload. Resend them, then complete the upload again.",
                (await ManagementSession.JsonAsync(conflict)).GetProperty("detail").GetString());
            Assert.False(await Seed.QueryAsync<bool>(factory,
                "SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @key UNION ALL SELECT 1 FROM app.artifact WHERE object_key = @key)",
                new { key }));
            using var resent = await driver.PutPartAsync(uploadId, replacement);
            Assert.Equal(HttpStatusCode.NoContent, resent.StatusCode);
        }

        using var retried = await driver.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        using var repeated = await driver.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
        var expected = staff ? HttpStatusCode.OK : HttpStatusCode.Accepted;
        Assert.Equal(expected, retried.StatusCode);
        Assert.Equal(expected, repeated.StatusCode);
        var firstResult = await ManagementSession.JsonAsync(retried);
        var repeatedResult = await ManagementSession.JsonAsync(repeated);
        if (staff)
        {
            Assert.Equal("completed", firstResult.GetProperty("status").GetString());
            Assert.Equal("completed", repeatedResult.GetProperty("status").GetString());
            Assert.Equal(uploadId, repeatedResult.GetProperty("uploadId").GetGuid());
        }
        else
        {
            Assert.Equal(firstResult.GetProperty("videoId").GetGuid(), repeatedResult.GetProperty("videoId").GetGuid());
        }
        Assert.Equal(stage == "part" ? replacement : "{}"u8.ToArray(), await ReadObjectAsync(factory, key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_session_creation_is_reconciled_after_restart_without_aborting_a_tracked_upload(bool staff)
    {
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        string orphanKey, trackedKey;
        await using (var before = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false")))
        {
            dependencies = before.Dependencies;
            var (coach, matchId) = await CoachAndMatchAsync(before);
            using var driver = new UploadDriver((await ClientSession.SignInAsync(before, coach), matchId));
            if (staff)
            {
                var administrator = await Seed.MemberAsync(before, "Ada Admin", true);
                var video = await MediaSeed.AcceptedVideoAsync(before, matchId, coach.Id, [1, 2, 3]);
                var (_, jobId) = await StaffSeed.JobAsync(before, video.Id, coach.Id);
                using var manager = StaffSession.For(before, (await StaffSeed.ManagerAsync(before, administrator.Id)).Secret);
                var (_, credential) = await manager.ClaimAsync(jobId);
                driver.UseStaff(StaffSession.For(before, credential));
            }

            var tracked = await driver.UploadAsync();
            trackedKey = await Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @tracked", new { tracked });
            await Seed.ExecuteAsync(before, "ALTER TABLE app.upload_session ADD CONSTRAINT test_insert_failure CHECK (file_name NOT LIKE 'fail%')");
            using var failed = await driver.CreateAsync("fail");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            orphanKey = await Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_creation");
            Assert.Equal(1, await Seed.QueryAsync<int>(before, "SELECT count(*)::int FROM app.upload_session"));
            Assert.True(await MultipartExistsAsync(dependencies, orphanKey, ct));
            Assert.True(await MultipartExistsAsync(dependencies, trackedKey, ct));
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" });
        after.Time.Advance(UploadSessionService.CreationCleanupDelay);
        await after.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        Assert.False(await MultipartExistsAsync(dependencies, orphanKey, ct));
        Assert.True(await MultipartExistsAsync(dependencies, trackedKey, ct));
        Assert.Equal(0, await Seed.QueryAsync<int>(after, "SELECT count(*)::int FROM app.upload_creation"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_uploads_recover_storage_cleanup_after_restart_without_deleting_committed_objects(bool staff)
    {
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        string orphanKey, committedKey;
        Guid orphanId;
        await using (var before = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false")))
        {
            dependencies = before.Dependencies;
            var (coach, matchId) = await CoachAndMatchAsync(before);
            using var relay = new UploadDriver((await ClientSession.SignInAsync(before, coach), matchId));
            if (staff)
            {
                var administrator = await Seed.MemberAsync(before, "Ada Admin", true);
                var video = await MediaSeed.AcceptedVideoAsync(before, matchId, coach.Id, [1, 2, 3]);
                var (_, jobId) = await StaffSeed.JobAsync(before, video.Id, coach.Id);
                using var manager = StaffSession.For(before, (await StaffSeed.ManagerAsync(before, administrator.Id)).Secret);
                var (_, credential) = await manager.ClaimAsync(jobId);
                relay.UseStaff(StaffSession.For(before, credential));
            }

            orphanId = await relay.UploadAsync();
            var committed = await relay.UploadAsync();
            orphanKey = await KeyAsync(orphanId);
            committedKey = await KeyAsync(committed);
            var services = before.Services;
            var store = services.GetRequiredService<ObjectStore>();
            var uploads = services.GetRequiredService<UploadSessionService>();
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (staff)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uploads.CompleteAsync(orphanId, async (_, _, _) =>
                {
                    await cancelled.CancelAsync();
                    cancelled.Token.ThrowIfCancellationRequested();
                }, cancelled.Token));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => uploads.CompleteAsync(orphanId,
                    (_, _, _) => throw new InvalidOperationException("Synthetic failure after completing in S3."), ct));
            }

            Assert.NotNull(await store.GetInfoAsync(orphanKey, ct));
            Assert.Equal("open", await Seed.QueryAsync<string>(before, "SELECT status FROM app.upload_session WHERE id = @orphanId", new { orphanId }));
            Assert.False(await Seed.QueryAsync<bool>(before,
                "SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @orphanKey UNION ALL SELECT 1 FROM app.artifact WHERE object_key = @orphanKey)",
                new { orphanKey }));
            using var completed = await relay.SendAsync(HttpMethod.Post, $"/{committed}/complete");
            Assert.Equal(staff ? HttpStatusCode.OK : HttpStatusCode.Accepted, completed.StatusCode);
            using var closed = await relay.SendAsync(HttpMethod.Delete, $"/{orphanId}");
            Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);
            using var cancelCompleted = await relay.SendAsync(HttpMethod.Delete, $"/{committed}");
            Assert.Equal(HttpStatusCode.Conflict, cancelCompleted.StatusCode);

            using var unavailable = new ObjectStore(Options.Create(new ObjectStoreOptions
            {
                Endpoint = dependencies.ObjectStoreEndpoint,
                Bucket = dependencies.Bucket,
                AccessKey = "synthetic-invalid-key",
                SecretKey = "synthetic-invalid-secret",
            }), before.Time);
            var worker = new AbandonedUploadCleanup(services.GetRequiredService<PlatformDatabase>(), services.GetRequiredService<PlatformReadiness>(),
                unavailable, before.Time, services.GetRequiredService<IConfiguration>(), NullLogger<AbandonedUploadCleanup>.Instance);
            await worker.RunOnceAsync(ct);
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT status = 'aborted' AND cleanup_due_at > @now FROM app.upload_session WHERE id = @orphanId", new { orphanId, now = before.Time.GetUtcNow() }));
            Assert.NotNull(await store.GetInfoAsync(orphanKey, ct));

            Task<string> KeyAsync(Guid id) => Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" });
        after.Time.Advance(TimeSpan.FromSeconds(31));
        await after.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        var recoveredStore = after.Services.GetRequiredService<ObjectStore>();
        Assert.Null(await recoveredStore.GetInfoAsync(orphanKey, ct));
        Assert.NotNull(await recoveredStore.GetInfoAsync(committedKey, ct));
        Assert.True(await Seed.QueryAsync<bool>(after,
            "SELECT cleanup_due_at IS NULL AND result_id IS NULL FROM app.upload_session WHERE id = @orphanId", new { orphanId }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleanup_retries_a_missing_bucket_until_multipart_abort_is_confirmed(bool alreadyRemoved)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        var failure = new StorageRequestFailure(request =>
            request.Method == HttpMethod.Delete && request.RequestUri?.Query.Contains("uploadId=", StringComparison.Ordinal) == true,
            HttpStatusCode.NotFound, "NoSuchBucket", includeObjectPath: true);
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                DiagnosticLogs.Capture(services, logs);
            });
        using var upload = new UploadDriver(await CoachWithMatchAsync(factory));
        var uploadId = await upload.UploadAsync();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var services = factory.Services;
        var store = services.GetRequiredService<ObjectStore>();
        if (alreadyRemoved)
        {
            var multipartId = await Seed.QueryAsync<string>(factory,
                "SELECT s3_upload_id FROM app.upload_session WHERE id = @uploadId", new { uploadId });
            await store.AbortMultipartUploadAsync(key, multipartId, ct);
        }

        Assert.Equal(!alreadyRemoved, await MultipartExistsAsync(factory.Dependencies, key, ct));
        using var content = new MemoryStream("{}"u8.ToArray());
        await store.PutAsync(key, content, "application/octet-stream", ct);
        using var close = await upload.SendAsync(HttpMethod.Delete, $"/{uploadId}");
        Assert.Equal(HttpStatusCode.NoContent, close.StatusCode);

        var cleanup = services.GetRequiredService<AbandonedUploadCleanup>();
        failure.FailRequests();
        await cleanup.RunOnceAsync(ct);
        Assert.Contains(logs.Entries, entry => entry.Contains($"Cleanup for closed upload {uploadId}", StringComparison.Ordinal)
            && entry.Contains("HTTP 404", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains("private storage diagnostic", StringComparison.Ordinal));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT status = 'aborted' AND result_id IS NULL AND cleanup_due_at > @now FROM app.upload_session WHERE id = @uploadId",
            new { uploadId, now = factory.Time.GetUtcNow() }));
        Assert.Equal(!alreadyRemoved, await MultipartExistsAsync(factory.Dependencies, key, ct));
        Assert.NotNull(await store.GetInfoAsync(key, ct));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));

        failure.RestoreRequests();
        factory.Time.Advance(TimeSpan.FromSeconds(31));
        await cleanup.RunOnceAsync(ct);
        Assert.False(await MultipartExistsAsync(factory.Dependencies, key, ct));
        Assert.Null(await store.GetInfoAsync(key, ct));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT status = 'aborted' AND result_id IS NULL AND cleanup_due_at IS NULL FROM app.upload_session WHERE id = @uploadId",
            new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));
    }

    [Fact]
    public async Task Cleanup_retries_fallback_failures_in_both_queues_without_private_diagnostics()
    {
        var ct = TestContext.Current.CancellationToken;
        var failure = new StorageRequestFailure(request =>
            (request.Method == HttpMethod.Delete && request.RequestUri?.Query.Contains("uploadId=", StringComparison.Ordinal) == true)
            || (request.Method == HttpMethod.Get && request.RequestUri?.Query.Contains("uploads", StringComparison.Ordinal) == true),
            HttpStatusCode.InternalServerError, exception: StorageRequestFailure.PrivatePathFailure);
        using var logs = DiagnosticLogs.Create();
        await using var provisioned = await CreateAsync();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                DiagnosticLogs.Capture(services, logs);
            });
        using var upload = new UploadDriver(await CoachWithMatchAsync(factory));
        var id = await upload.UploadAsync();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        using var canceled = await upload.SendAsync(HttpMethod.Delete, $"/{id}");
        Assert.Equal(HttpStatusCode.NoContent, canceled.StatusCode);

        const string orphan = "private/unfinished-creation/source";
        var services = factory.Services;
        var store = services.GetRequiredService<ObjectStore>();
        await store.CreateMultipartUploadAsync(orphan, "video/x-matroska", ct);
        await services.GetRequiredService<PlatformDatabase>().WriteAsync(
            s => UploadCreationQueue.AddAsync(s, orphan, factory.Time.GetUtcNow(), ct), ct);
        var cleanup = services.GetRequiredService<AbandonedUploadCleanup>();

        failure.FailRequests();
        await cleanup.RunOnceAsync(ct);
        Assert.Contains(logs.Entries, entry => entry.Contains($"Cleanup for closed upload {id} failed and will be retried: IOException",
            StringComparison.Ordinal));
        Assert.Contains(logs.Entries, entry => entry.Contains("Cleanup for an uncommitted upload creation failed and will be retried: IOException",
            StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains("Private storage failure at", StringComparison.Ordinal)
            || entry.Contains(key, StringComparison.Ordinal) || entry.Contains(orphan, StringComparison.Ordinal));
        Assert.True(await Seed.QueryAsync<bool>(factory, """
            SELECT (SELECT cleanup_due_at > @now AND result_id IS NULL FROM app.upload_session WHERE id = @id)
                AND (SELECT cleanup_due_at > @now FROM app.upload_creation WHERE target_key = @orphan)
            """, new { id, orphan, now = factory.Time.GetUtcNow() }));

        failure.RestoreRequests();
        factory.Time.Advance(TimeSpan.FromSeconds(31));
        await cleanup.RunOnceAsync(ct);
        Assert.False(await MultipartExistsAsync(factory.Dependencies, key, ct));
        Assert.False(await MultipartExistsAsync(factory.Dependencies, orphan, ct));
        Assert.True(await Seed.QueryAsync<bool>(factory, """
            SELECT (SELECT cleanup_due_at IS NULL AND result_id IS NULL FROM app.upload_session WHERE id = @id)
                AND NOT EXISTS (SELECT 1 FROM app.upload_creation WHERE target_key = @orphan)
            """, new { id, orphan }));
    }

    [Fact]
    public async Task Stalled_multipart_abort_is_retried_after_restart_without_blocking_the_next_upload()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new Dictionary<string, string?>
        {
            ["Herberger:Workflows:Enabled"] = "false",
            ["Herberger:Uploads:CleanupEnabled"] = "false",
        };
        var pause = new StorageRequestPause(request =>
            request.Method == HttpMethod.Delete && request.RequestUri?.Query.Contains("uploadId=", StringComparison.Ordinal) == true);
        await using var provisioned = await CreateAsync();
        var dependencies = provisioned.Dependencies;
        Guid firstId;
        string firstKey;
        await using (var before = new PlatformFactory(dependencies, settings, services => services.AddSingleton<HttpClientFactory>(pause)))
        {
            using var driver = new UploadDriver(await CoachWithMatchAsync(before));
            firstId = await driver.UploadAsync();
            var nextId = await driver.UploadAsync();
            firstKey = await KeyAsync(firstId);
            var nextKey = await KeyAsync(nextId);
            using var firstClose = await driver.SendAsync(HttpMethod.Delete, $"/{firstId}");
            Assert.Equal(HttpStatusCode.NoContent, firstClose.StatusCode);
            before.Time.Advance(TimeSpan.FromSeconds(1));
            using var nextClose = await driver.SendAsync(HttpMethod.Delete, $"/{nextId}");
            Assert.Equal(HttpStatusCode.NoContent, nextClose.StatusCode);

            using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
            guard.CancelAfter(TimeSpan.FromSeconds(15));
            pause.Arm();
            var sweep = before.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(guard.Token);
            await pause.Paused.WaitAsync(guard.Token);
            before.Time.Advance(TimeSpan.FromSeconds(5));
            await sweep;
            Assert.True(await MultipartExistsAsync(dependencies, firstKey, ct));
            Assert.False(await MultipartExistsAsync(dependencies, nextKey, ct));
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT cleanup_due_at > @now FROM app.upload_session WHERE id = @firstId",
                new { firstId, now = before.Time.GetUtcNow() }));
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT cleanup_due_at IS NULL FROM app.upload_session WHERE id = @nextId", new { nextId }));

            Task<string> KeyAsync(Guid id) => Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        }

        await using var after = new PlatformFactory(dependencies, settings);
        after.Time.Advance(TimeSpan.FromSeconds(36));
        await after.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        Assert.False(await MultipartExistsAsync(dependencies, firstKey, ct));
        Assert.True(await Seed.QueryAsync<bool>(after,
            "SELECT cleanup_due_at IS NULL AND result_id IS NULL FROM app.upload_session WHERE id = @firstId", new { firstId }));
    }

    [Fact]
    public async Task Unpublished_staff_uploads_are_reclaimed_in_batches_after_retry_and_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        Guid failedUpload, extraUpload, winner;
        string failedKey, extraKey, winnerKey;
        await using (var before = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false")))
        {
            dependencies = before.Dependencies;
            var club = await StaffSeed.ClubAsync(before, [1, 2, 3]);
            var (_, failingJob) = await StaffSeed.JobAsync(before, club.VideoId, club.Coach.Id);
            var secondVideo = await MediaSeed.AcceptedVideoAsync(before, club.MatchId, club.Coach.Id, [4]);
            var (analysisId, successfulJob) = await StaffSeed.JobAsync(before, secondVideo.Id, club.Coach.Id);
            using var manager = StaffSession.For(before, (await StaffSeed.ManagerAsync(before, club.Administrator.Id)).Secret);
            using var failing = StaffSession.For(before, (await manager.ClaimAsync(failingJob)).Credential);
            using var successful = StaffSession.For(before, (await manager.ClaimAsync(successfulJob)).Credential);
            failedUpload = await failing.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
            extraUpload = await successful.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
            winner = await successful.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
            using var failed = await failing.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "failed", failureReason = "Synthetic job failure", artifactUploadIds = new[] { failedUpload } });
            Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            using var succeeded = await successful.SendAsync(HttpMethod.Post, "/job/outcome",
                new { result = "succeeded", artifactUploadIds = new[] { winner } });
            Assert.Equal(HttpStatusCode.OK, succeeded.StatusCode);

            failedKey = await KeyAsync(failedUpload);
            extraKey = await KeyAsync(extraUpload);
            winnerKey = await KeyAsync(winner);
            var services = before.Services;
            using var unavailable = new ObjectStore(Options.Create(new ObjectStoreOptions
            {
                Endpoint = dependencies.ObjectStoreEndpoint,
                Bucket = dependencies.Bucket,
                AccessKey = "synthetic-invalid-key",
                SecretKey = "synthetic-invalid-secret",
            }), before.Time);
            var worker = new AbandonedUploadCleanup(services.GetRequiredService<PlatformDatabase>(), services.GetRequiredService<PlatformReadiness>(),
                unavailable, before.Time, services.GetRequiredService<IConfiguration>(), NullLogger<AbandonedUploadCleanup>.Instance);
            await worker.RunOnceAsync(ct);
            Assert.Equal(2, await Seed.QueryAsync<int>(before, """
                SELECT count(*)::int FROM app.upload_session
                WHERE id IN (@failedUpload, @extraUpload) AND status = 'aborted' AND cleanup_due_at > @now
                """, new { failedUpload, extraUpload, now = before.Time.GetUtcNow() }));
            Assert.Equal("completed", await Seed.QueryAsync<string>(before, "SELECT status FROM app.upload_session WHERE id = @winner", new { winner }));
            var store = services.GetRequiredService<ObjectStore>();
            Assert.NotNull(await store.GetInfoAsync(failedKey, ct));
            Assert.NotNull(await store.GetInfoAsync(extraKey, ct));
            Assert.NotNull(await store.GetInfoAsync(winnerKey, ct));

            await Seed.ExecuteAsync(before, """
                INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
                SELECT result_id, @analysisId, owner_job_attempt_id, 'detection-results', target_key, content_type, declared_size, created_at
                FROM app.upload_session WHERE id = @winner;

                INSERT INTO app.upload_session (id, purpose, owner_job_attempt_id, file_name, content_type, target_key,
                    s3_upload_id, declared_size, part_size, part_count, status, result_id, created_at, last_activity_at, cleanup_due_at)
                SELECT gen_random_uuid(), purpose, owner_job_attempt_id, file_name, content_type, 'unused-fixture/' || i,
                    s3_upload_id, declared_size, part_size, part_count, 'completed', gen_random_uuid(), created_at,
                    last_activity_at, @due
                FROM app.upload_session CROSS JOIN generate_series(1, @size) AS i WHERE id = @failedUpload
                """, new { analysisId, winner, failedUpload, size = UploadCleanupQueue.BatchSize + 1, due = before.Time.GetUtcNow().AddSeconds(31) });

            Task<string> KeyAsync(Guid id) => Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        }

        await using var after = new PlatformFactory(dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" });
        after.Time.Advance(TimeSpan.FromSeconds(31));
        var cleanup = after.Services.GetRequiredService<AbandonedUploadCleanup>();
        await cleanup.RunOnceAsync(ct);
        Assert.Equal(2, await Seed.QueryAsync<int>(after, """
            SELECT count(*)::int FROM app.upload_session WHERE target_key LIKE 'unused-fixture/%' AND status = 'completed'
            """));
        await cleanup.RunOnceAsync(ct);
        Assert.Equal(0, await Seed.QueryAsync<int>(after, """
            SELECT count(*)::int FROM app.upload_session
            WHERE (target_key LIKE 'unused-fixture/%' OR id IN (@failedUpload, @extraUpload, @winner)) AND cleanup_due_at IS NOT NULL
            """, new { failedUpload, extraUpload, winner }));
        var recoveredStore = after.Services.GetRequiredService<ObjectStore>();
        Assert.Null(await recoveredStore.GetInfoAsync(failedKey, ct));
        Assert.Null(await recoveredStore.GetInfoAsync(extraKey, ct));
        Assert.NotNull(await recoveredStore.GetInfoAsync(winnerKey, ct));
        Assert.Equal(1, await Seed.QueryAsync<int>(after, "SELECT count(*)::int FROM app.artifact WHERE object_key = @winnerKey", new { winnerKey }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_coaching_access_denies_completion_and_reclaims_the_unpublished_object(bool archiveTeam)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false"));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var upload = new UploadDriver((await ClientSession.SignInAsync(factory, coach), matchId));
        var uploadId = await upload.UploadAsync();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        Task<HttpResponseMessage>? request = null;
        await database.WriteAsync(async session =>
        {
            if (archiveTeam)
            {
                Assert.True(await new ArchiveTeamCommand(teamId, PlatformFactory.Start, version).ExecuteAsync(session, ct));
            }
            else
            {
                Assert.Equal(version + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, version)
                    .ExecuteAsync(session, ct)).Value);
            }

            request = upload.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (await store.GetInfoAsync(key, timeout.Token) is null)
            {
                Assert.False(request.IsCompleted, "Completion must wait for the team change before publishing.");
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
        }, ct);

        using var denied = await request!;
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(denied);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @id AND reason = 'out-of-scope'
            """, new { coach.Id }));
        Assert.Equal("aborted", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @key)", new { key }));
        await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        Assert.Null(await store.GetInfoAsync(key, ct));
    }

    [Theory]
    [InlineData(false, "missing")]
    [InlineData(false, "changed")]
    [InlineData(true, "missing")]
    [InlineData(true, "changed")]
    [InlineData(false, "lost")]
    [InlineData(false, "assembled")]
    [InlineData(true, "lost")]
    [InlineData(true, "assembled")]
    public async Task Multipart_reconciliation_conflicts_require_current_authorization(bool staff, string state)
    {
        var ct = TestContext.Current.CancellationToken;
        var putPart = state is "lost" or "assembled";
        var pause = new StorageRequestPause(request =>
            putPart ? request.Method == HttpMethod.Head
                : request.Method == HttpMethod.Get && request.RequestUri?.Query.Contains("uploadId=", StringComparison.Ordinal) == true,
            afterResponse: !putPart);
        await using var provisioned = await CreateAsync();
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:Uploads:CleanupEnabled"] = "false" },
            services => services.AddSingleton<HttpClientFactory>(pause));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var upload = new UploadDriver((await ClientSession.SignInAsync(factory, coach), matchId));
        var callerId = coach.Id;
        var managerId = Guid.Empty;
        if (staff)
        {
            var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
            var (_, jobId) = await StaffSeed.JobAsync(factory, video.Id, coach.Id);
            var registration = await StaffSeed.ManagerAsync(factory, administrator.Id);
            managerId = registration.Id;
            using var manager = StaffSession.For(factory, registration.Secret);
            var (attemptId, credential) = await manager.ClaimAsync(jobId);
            callerId = attemptId;
            upload.UseStaff(StaffSession.For(factory, credential));
        }

        using var created = await upload.CreateAsync("incomplete");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        if (state is "changed" or "assembled")
        {
            using var part = await upload.PutPartAsync(uploadId, "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        }

        if (state == "changed")
        {
            await Seed.ExecuteAsync(factory, "UPDATE app.upload_part SET etag = 'stale-fixture-etag' WHERE upload_session_id = @uploadId",
                new { uploadId });
        }

        if (putPart)
        {
            var multipartId = await Seed.QueryAsync<string>(factory, "SELECT s3_upload_id FROM app.upload_session WHERE id = @uploadId", new { uploadId });
            if (state == "assembled")
            {
                var etag = await Seed.QueryAsync<string>(factory, "SELECT etag FROM app.upload_part WHERE upload_session_id = @uploadId", new { uploadId });
                await store.CompleteMultipartUploadAsync(key, multipartId, [new UploadedPart(1, etag)], ct);
            }
            else
            {
                await store.AbortMultipartUploadAsync(key, multipartId, ct);
            }
        }

        Task<HttpResponseMessage> RequestAsync() => putPart ? upload.PutPartAsync(uploadId, "{}"u8.ToArray())
            : upload.SendAsync(HttpMethod.Post, $"/{uploadId}/complete");

        using var conflict = await RequestAsync();
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(state switch
        {
            "changed" => "Parts 1 no longer match the recorded upload. Resend them, then complete the upload again.",
            "missing" => "Parts 1 haven't arrived. Send them, then complete the upload again.",
            "lost" => "The stored parts for this upload are no longer available. Start a new upload.",
            "assembled" => "The file is already assembled. Complete this upload without sending more parts.",
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        }, (await ManagementSession.JsonAsync(conflict)).GetProperty("detail").GetString());

        using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        guard.CancelAfter(TimeSpan.FromSeconds(15));
        pause.Arm();
        var request = RequestAsync();
        try
        {
            await pause.Paused.WaitAsync(guard.Token);
            if (staff && putPart)
            {
                factory.Time.Advance(JobAttempt.ClaimLifetime);
            }
            else if (staff)
            {
                var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
                Assert.True(await coordinator.ReleaseAsync(callerId, managerId, guard.Token));
            }
            else
            {
                var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
                var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
                await factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
                    Assert.Equal(version + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, version)
                        .ExecuteAsync(session, guard.Token)).Value), guard.Token);
            }
        }
        finally
        {
            pause.Resume();
        }

        using var denied = await request.WaitAsync(guard.Token);
        Assert.Equal(staff ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, denied.StatusCode);
        await (staff ? ResponseSchemaValidator.Staff : ResponseSchemaValidator.Client).AssertMatchesAsync(denied);
        Assert.Equal(staff ? "https://herberger.app/problems/unauthenticated" : "https://herberger.app/problems/not-found",
            await ManagementSession.ProblemTypeAsync(denied));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @callerId AND reason = @reason
            """, new { callerId, reason = staff ? "unauthenticated" : "out-of-scope" }));
        Assert.True(await Seed.QueryAsync<bool>(factory, """
            SELECT status <> 'completed' AND result_id IS NULL FROM app.upload_session WHERE id = @uploadId
            """, new { uploadId }));
        Assert.False(await Seed.QueryAsync<bool>(factory, """
            SELECT EXISTS (SELECT 1 FROM app.video WHERE source_key = @key UNION ALL SELECT 1 FROM app.artifact WHERE object_key = @key)
            """, new { key }));
        Assert.Equal(state == "assembled", await store.GetInfoAsync(key, ct) is not null);
    }

    [Theory]
    [InlineData(false, "part")]
    [InlineData(false, "part-closing")]
    [InlineData(false, "complete")]
    [InlineData(false, "cancel")]
    [InlineData(false, "part-number")]
    [InlineData(false, "part-length")]
    [InlineData(true, "part")]
    [InlineData(true, "part-closing")]
    [InlineData(true, "complete")]
    [InlineData(true, "cancel")]
    [InlineData(true, "part-number")]
    [InlineData(true, "part-length")]
    public async Task Upload_state_responses_require_current_authorization(bool staff, string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false"));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var upload = new UploadDriver((await ClientSession.SignInAsync(factory, coach), matchId));
        var callerId = coach.Id;
        if (staff)
        {
            var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
            var (_, jobId) = await StaffSeed.JobAsync(factory, video.Id, coach.Id);
            var registration = await StaffSeed.ManagerAsync(factory, administrator.Id);
            using var manager = StaffSession.For(factory, registration.Secret);
            var (attemptId, credential) = await manager.ClaimAsync(jobId);
            callerId = attemptId;
            upload.UseStaff(StaffSession.For(factory, credential));
        }

        var uploadId = await upload.UploadAsync();
        var path = $"/{uploadId}";
        Task<HttpResponseMessage> RequestAsync() => operation switch
        {
            "part" or "part-closing" => upload.PutPartAsync(uploadId, "{}"u8.ToArray()),
            "part-number" => upload.PutPartAsync(uploadId, "{}"u8.ToArray(), partNumber: 2),
            "part-length" => upload.PutPartAsync(uploadId, " "u8.ToArray()),
            "complete" => upload.SendAsync(HttpMethod.Post, $"{path}/complete"),
            "cancel" => upload.SendAsync(HttpMethod.Delete, path),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        if (operation is "part-number" or "part-length")
        {
            using var invalid = await RequestAsync();
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var number = operation == "part-number";
            var errors = (await ManagementSession.JsonAsync(invalid)).GetProperty("errors");
            Assert.Equal(number ? "Use a part number from 1 to 1." : "Part 1 must be exactly 2 bytes. Send the part again.",
                errors.GetProperty(number ? "partNumber" : "body")[0].GetString());
        }
        else if (operation != "part-closing")
        {
            var completed = operation == "cancel";
            using var closed = completed
                ? await upload.SendAsync(HttpMethod.Post, $"{path}/complete")
                : await upload.SendAsync(HttpMethod.Delete, path);
            Assert.Equal(completed ? (staff ? HttpStatusCode.OK : HttpStatusCode.Accepted) : HttpStatusCode.NoContent, closed.StatusCode);
            using var replay = completed
                ? await upload.SendAsync(HttpMethod.Post, $"{path}/complete")
                : await upload.SendAsync(HttpMethod.Delete, path);
            Assert.Equal(closed.StatusCode, replay.StatusCode);
            using var conflict = await RequestAsync();
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal(completed
                    ? "This upload is already complete. Nothing more needs to be sent."
                    : "This upload was cancelled or expired after 24 hours without activity. Start a new upload.",
                (await ManagementSession.JsonAsync(conflict)).GetProperty("detail").GetString());
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var pending = await factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
        {
            var status = await new LockUploadSessionQuery(uploadId).ExecuteAsync(session, token);
            if (operation == "part-closing")
            {
                Assert.Equal("open", status);
                Assert.True(await new AbortUploadSessionCommand(uploadId, factory.Time.GetUtcNow()).ExecuteAsync(session, token));
            }

            var request = RequestAsync();
            var blocker = session.Connection.ProcessID;
            while (!request.IsCompleted && !await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock'
                      AND @blocker = ANY(pg_blocking_pids(pid)))
                """, new { blocker }))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), token);
            }

            if (staff)
            {
                factory.Time.Advance(JobAttempt.ClaimLifetime);
            }
            else
            {
                var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
                var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
                Assert.Equal(version + 1, (await new SetTeamCoachesCommand(teamId, [], factory.Time.GetUtcNow(), version)
                    .ExecuteAsync(session, token)).Value);
            }

            return request;
        }, token);

        using var denied = await pending.WaitAsync(token);
        Assert.Equal(staff ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, denied.StatusCode);
        await (staff ? ResponseSchemaValidator.Staff : ResponseSchemaValidator.Client).AssertMatchesAsync(denied);
        Assert.Equal(staff ? "https://herberger.app/problems/unauthenticated" : "https://herberger.app/problems/not-found",
            await ManagementSession.ProblemTypeAsync(denied));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @callerId AND reason = @reason
            """, new { callerId, reason = staff ? "unauthenticated" : "out-of-scope" }));
    }

    [Theory]
    [InlineData("create", "team")]
    [InlineData("part", "match")]
    [InlineData("cancel", "member")]
    public async Task Lost_coaching_access_denies_upload_writes_and_leaves_storage_reclaimable(string operation, string lockedTable)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync(("Herberger:Uploads:CleanupEnabled", "false"));
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var path = $"/matches/{matchId}/videos/uploads";
        var payload = new { fileName = "test.mkv", sizeBytes = 2L, contentType = "video/x-matroska" };
        var uploadId = Guid.Empty;
        if (operation != "create")
        {
            using var created = await client.SendAsync(HttpMethod.Post, path, payload);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        }

        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? request = null;
        await database.WriteAsync(async session =>
        {
            switch (operation)
            {
                case "create":
                    var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
                    var teamVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
                    Assert.Equal(teamVersion + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, teamVersion)
                        .ExecuteAsync(session, ct)).Value);
                    request = client.SendAsync(HttpMethod.Post, path, payload);
                    break;
                case "part":
                    var stamp = await Seed.QueryAsync<string>(factory, "SELECT security_stamp FROM app.member WHERE id = @Id", new { coach.Id });
                    Assert.True(await new ArchiveMatchCommand(matchId, coach.Id, stamp, PlatformFactory.Start).ExecuteAsync(session, ct));
                    request = client.PutPartAsync(matchId, uploadId, 1, "{}"u8.ToArray());
                    break;
                case "cancel":
                    var memberVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.member WHERE id = @Id", new { coach.Id });
                    Assert.Equal(memberVersion + 1, await new RevokeMemberCommand(coach.Id, Guid.NewGuid().ToString("N"), PlatformFactory.Start, memberVersion)
                        .ExecuteAsync(session, ct));
                    request = client.SendAsync(HttpMethod.Delete, $"{path}/{uploadId}");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock'
                      AND query LIKE @query AND query LIKE '%FOR SHARE%')
                """, new { query = $"%FROM app.{lockedTable}%" }))
            {
                Assert.False(request.IsCompleted, "The upload write must wait for the authorization change.");
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
        }, ct);

        using var denied = await request!;
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(denied);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @Id AND reason = 'out-of-scope'
            """, new { coach.Id }));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.upload_part)"));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.video)"));

        string key;
        if (operation == "create")
        {
            Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.upload_session)"));
            key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_creation");
            factory.Time.Advance(UploadSessionService.CreationCleanupDelay);
        }
        else
        {
            Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
            key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
            if (operation == "part")
            {
                var s3UploadId = await Seed.QueryAsync<string>(factory, "SELECT s3_upload_id FROM app.upload_session WHERE id = @uploadId", new { uploadId });
                var parts = await factory.Services.GetRequiredService<ObjectStore>().ListMultipartPartEtagsAsync(key, s3UploadId, ct);
                Assert.Contains(1, parts.Keys);
            }

            factory.Time.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        }

        Assert.True(await MultipartExistsAsync(factory.Dependencies, key, ct));
        await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        Assert.False(await MultipartExistsAsync(factory.Dependencies, key, ct));
    }

    private static async Task<bool> MultipartExistsAsync(PlatformDependencies dependencies, string key, CancellationToken cancellationToken)
    {
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = dependencies.ObjectStoreEndpoint.ToString(), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        var page = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = dependencies.Bucket, Prefix = key },
            cancellationToken);
        return (page.MultipartUploads ?? []).Any(upload => upload.Key == key);
    }

    private sealed class UploadDriver((ClientSession Client, Guid MatchId) video) : IDisposable
    {
        private StaffSession? _staff;

        public void UseStaff(StaffSession staff) => _staff = staff;

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string suffix, object? payload = null) =>
            _staff is null ? video.Client.SendAsync(method, $"/matches/{video.MatchId}/videos/uploads{suffix}", payload)
                : _staff.SendAsync(method, $"/job/artifacts/uploads{suffix}", payload);

        public Task<HttpResponseMessage> CreateAsync(string name) =>
            SendAsync(HttpMethod.Post, "", _staff is null
                ? (object)new { fileName = $"{name}.mkv", sizeBytes = 2L, contentType = "video/x-matroska" }
                : new { fileName = $"{name}.json", sizeBytes = 2L, contentType = "application/json", kind = "detection-results" });

        public Task<HttpResponseMessage> PutPartAsync(Guid id, byte[] content, int partNumber = 1) =>
            _staff is null ? video.Client.PutPartAsync(video.MatchId, id, partNumber, content) : _staff.PutPartAsync(id, partNumber, content);

        public async Task<Guid> UploadAsync()
        {
            using var created = await CreateAsync("test");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
            using var part = await PutPartAsync(id, "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
            return id;
        }

        private sealed class PartWriteObserver : HttpClientFactory
        {
            private readonly TaskCompletionSource _firstByte = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task FirstByte => _firstByte.Task;

            public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new Handler(_firstByte));

            private sealed class Handler(TaskCompletionSource firstByte) : DelegatingHandler(new SocketsHttpHandler())
            {
                protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    if (request.Method == HttpMethod.Put && request.RequestUri?.Query.Contains("partNumber=", StringComparison.Ordinal) == true &&
                        request.Content is { } part)
                    {
                        using var observed = new ObservedContent(part, firstByte);
                        request.Content = observed;
                        try
                        {
                            return await base.SendAsync(request, cancellationToken);
                        }
                        finally
                        {
                            request.Content = part;
                        }
                    }

                    return await base.SendAsync(request, cancellationToken);
                }
            }

            private sealed class ObservedContent(HttpContent part, TaskCompletionSource firstByte) : HttpContent
            {
                protected override bool TryComputeLength(out long length)
                {
                    length = part.Headers.ContentLength.GetValueOrDefault();
                    return part.Headers.ContentLength.HasValue;
                }

                protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
                    SerializeToStreamAsync(stream, context, CancellationToken.None);

                protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
                    part.CopyToAsync(new ObservedStream(stream, firstByte), context, cancellationToken);
            }

            private sealed class ObservedStream(Stream stream, TaskCompletionSource firstByte) : WrapperStream(stream)
            {
                public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
                {
                    await stream.WriteAsync(buffer, cancellationToken);
                    if (!buffer.IsEmpty)
                    {
                        firstByte.TrySetResult();
                    }
                }
            }
        }

        public void Dispose()
        {
            _staff?.Dispose();
            video.Client.Dispose();
        }
    }

    // Intake would inspect the uploaded bytes in the background; these tests are about the upload alone.
    private Task<PlatformFactory> CreateAsync(params (string Key, string Value)[] settings) =>
        PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            SmtpCaptureServer.UnreachablePort(),
            settings.Append((Key: "Herberger:Workflows:Enabled", Value: "false")).ToDictionary(s => s.Key, s => (string?)s.Value));

    internal static async Task<(ClientSession Client, Guid MatchId)> CoachWithMatchAsync(PlatformFactory factory)
    {
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        return (await ClientSession.SignInAsync(factory, coach), matchId);
    }

    internal static async Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory)
    {
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, coach.Id);
        await MediaSeed.StoreAsync(factory);
        return (coach, matchId);
    }

    internal static byte[] Bytes(long length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    internal static async Task<byte[]> ReadObjectAsync(PlatformFactory factory, string key)
    {
        var url = await factory.Services.GetRequiredService<ObjectStore>().GetPresignedReadUrlAsync(key);
        using var http = new HttpClient();
        return await http.GetByteArrayAsync(new Uri(url), TestContext.Current.CancellationToken);
    }
}
