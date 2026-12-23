using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Media;

/// <summary>Resumable video uploads through the Client API (research R5; FR-019 and its edge cases).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class UploadSessionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const long PartSize = UploadSessionService.MinPartSize;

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
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutPartAsync(matchId, uploadId, 2, second)).StatusCode);

        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        var stored = await ReadObjectAsync(factory, sourceKey);
        Assert.Equal(first.Concat(second), stored);
    }

    [Fact]
    public async Task Replacing_a_part_before_its_etag_commit_fails_requires_resending_only_that_part()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var firstPart = Bytes(PartSize, 1);
        var replacement = Bytes(10, 3);
        var created = await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads",
            new { fileName = "game.mkv", sizeBytes = PartSize + replacement.Length, contentType = "video/x-matroska" }));
        var uploadId = created.GetProperty("uploadId").GetGuid();
        var path = $"/matches/{matchId}/videos/uploads/{uploadId}";
        using var first = await client.PutPartAsync(matchId, uploadId, 1, firstPart);
        using var original = await client.PutPartAsync(matchId, uploadId, 2, Bytes(10, 2));
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, original.StatusCode);
        var originalEtag = await Seed.QueryAsync<string>(factory,
            "SELECT etag FROM app.upload_part WHERE upload_session_id = @uploadId AND part_number = 2", new { uploadId });

        await Seed.ExecuteAsync(factory, """
            CREATE FUNCTION app.fail_part_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE check_violation USING MESSAGE = 'Simulated failure committing the replacement ETag';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER fail_part_commit AFTER UPDATE ON app.upload_part
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.fail_part_commit();
            """);

        using var interrupted = await client.PutPartAsync(matchId, uploadId, 2, replacement);
        Assert.Equal(HttpStatusCode.InternalServerError, interrupted.StatusCode);
        Assert.Equal(originalEtag, await Seed.QueryAsync<string>(factory,
            "SELECT etag FROM app.upload_part WHERE upload_session_id = @uploadId AND part_number = 2", new { uploadId }));
        using var progressResponse = await client.GetAsync(path);
        var progress = await ManagementSession.JsonAsync(progressResponse);
        Assert.Equal([1], progress.GetProperty("receivedParts").EnumerateArray().Select(p => p.GetInt32()));
        using var incomplete = await client.SendAsync(HttpMethod.Post, $"{path}/complete");
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        Assert.Contains("Parts 2 need to be sent or resent", (await ManagementSession.JsonAsync(incomplete)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));

        await Seed.ExecuteAsync(factory, "DROP TRIGGER fail_part_commit ON app.upload_part");
        using var resent = await client.PutPartAsync(matchId, uploadId, 2, replacement);
        Assert.Equal(HttpStatusCode.NoContent, resent.StatusCode);
        using var completed = await client.SendAsync(HttpMethod.Post, $"{path}/complete");
        await AssertCompletedContentAsync(factory, completed, [.. firstPart, .. replacement]);
    }

    [Fact]
    public async Task Overlapping_resends_record_the_etag_of_the_last_part_written_to_rustfs()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateAsync(("Herberger:ObjectStore:Endpoint", relay.Endpoint.ToString()));
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var uploadId = await UploadSinglePartAsync(client, matchId);
        var latest = Bytes(10, 3);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var gate = relay.GateNextTransfer(1);
        var first = client.PutPartAsync(matchId, uploadId, 1, Bytes(10, 2));
        Task<HttpResponseMessage> second;
        try
        {
            await gate.Paused.WaitAsync(timeout.Token);
            second = client.PutPartAsync(matchId, uploadId, 1, latest);
            await WaitForUploadLockAsync(factory, second, timeout.Token);
        }
        finally
        {
            gate.Release();
        }

        using var firstResponse = await first.WaitAsync(timeout.Token);
        using var secondResponse = await second.WaitAsync(timeout.Token);
        Assert.Equal(HttpStatusCode.NoContent, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, secondResponse.StatusCode);
        using var completed = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
        await AssertCompletedContentAsync(factory, completed, latest);
    }

    [Fact]
    public async Task Completion_waits_for_a_resend_and_uses_its_committed_etag()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateAsync(("Herberger:ObjectStore:Endpoint", relay.Endpoint.ToString()));
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var uploadId = await UploadSinglePartAsync(client, matchId);
        var replacement = Bytes(10, 2);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var gate = relay.GateNextTransfer(1);
        var resend = client.PutPartAsync(matchId, uploadId, 1, replacement);
        Task<HttpResponseMessage> completing;
        try
        {
            await gate.Paused.WaitAsync(timeout.Token);
            completing = client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
            await WaitForUploadLockAsync(factory, completing, timeout.Token);
        }
        finally
        {
            gate.Release();
        }

        using var resent = await resend.WaitAsync(timeout.Token);
        using var completed = await completing.WaitAsync(timeout.Token);
        Assert.Equal(HttpStatusCode.NoContent, resent.StatusCode);
        await AssertCompletedContentAsync(factory, completed, replacement);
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

    [Fact]
    public async Task Uploads_over_the_configured_limit_get_413()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Media:MaxSizeBytes"] = "1000" });
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;

        var tooLarge = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 1001L, contentType = "video/x-matroska" });
        var atLimit = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 1000L, contentType = "video/x-matroska" });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal("https://herberger.app/problems/too-large", await ManagementSession.ProblemTypeAsync(tooLarge));
        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
    }

    [Fact]
    public async Task Multipart_creation_rolled_back_at_commit_is_cleaned_after_restart_without_touching_the_retry()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        using var scope = factory.Services.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        var cancellation = TestContext.Current.CancellationToken;
        var request = new UploadCreateRequest("game.mkv", 10, "video/x-matroska");
        using var s3 = new AmazonS3Client(
            new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = objectStore.Endpoint.ToString(), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        var bucket = factory.Dependencies.Bucket;
        await Seed.ExecuteAsync(factory, """
            CREATE FUNCTION app.fail_upload_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE check_violation USING MESSAGE = 'Simulated failure committing the upload';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER fail_upload_commit AFTER INSERT ON app.upload_session
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION app.fail_upload_commit();
            """);

        var failure = await Assert.ThrowsAsync<PostgresException>(() =>
            uploads.CreateAsync(UploadPurpose.Video, new UploadOwner(coach.Id, null), matchId, request, PartSize, cancellation));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.upload_session"));
        var interrupted = Assert.Single((await s3.ListMultipartUploadsAsync(
            new ListMultipartUploadsRequest { BucketName = bucket }, cancellation)).MultipartUploads);

        await Seed.ExecuteAsync(factory, "DROP TRIGGER fail_upload_commit ON app.upload_session");
        await using var restarted = new PlatformFactory(factory.Dependencies, new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        using var client = await ClientSession.SignInAsync(restarted, coach);
        var retryId = await UploadSinglePartAsync(client, matchId);
        var retryKey = await Seed.QueryAsync<string>(restarted, "SELECT target_key FROM app.upload_session WHERE id = @retryId", new { retryId });
        Assert.NotEqual(interrupted.Key, retryKey);

        using var cleanup = ActivatorUtilities.CreateInstance<AbandonedUploadCleanup>(
            restarted.Services, new FakeTimeProvider(restarted.Time.GetUtcNow().AddMinutes(30)));
        Assert.Equal(1, await cleanup.RunOnceAsync(cancellation));
        Assert.Equal(0, await cleanup.RunOnceAsync(cancellation));
        var remaining = Assert.Single((await s3.ListMultipartUploadsAsync(
            new ListMultipartUploadsRequest { BucketName = bucket }, cancellation)).MultipartUploads);
        Assert.Equal(retryKey, remaining.Key);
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

    [Fact]
    public async Task Failed_abort_is_retried_after_restart_and_cleanup_is_idempotent()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateAsync(("Herberger:ObjectStore:Endpoint", relay.Endpoint.ToString()));
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        using var scope = factory.Services.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        var uploadId = await UploadSinglePartAsync(client, matchId);
        var upload = (await uploads.GetAsync(uploadId, TestContext.Current.CancellationToken))!.Value;

        await relay.StopAsync();
        using var failed = await client.SendAsync(HttpMethod.Delete, $"/matches/{matchId}/videos/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal("aborted", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));

        await using var restarted = new PlatformFactory(factory.Dependencies, new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var cancellation = TestContext.Current.CancellationToken;
        var cleanup = restarted.Services.GetRequiredService<AbandonedUploadCleanup>();
        await cleanup.RunOnceAsync(cancellation);
        Assert.Equal(0, await cleanup.RunOnceAsync(cancellation));

        var store = restarted.Services.GetRequiredService<ObjectStore>();
        var missing = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => store.CompleteMultipartUploadAsync(
            upload.Session.TargetKey, upload.Session.S3UploadId, [new UploadedPart(1, Assert.Single(upload.Parts).Etag)], cancellation));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Null(await store.GetInfoAsync(upload.Session.TargetKey, cancellation));
    }

    [Fact]
    public async Task Failed_oldest_session_does_not_block_later_cleanup_and_is_retried()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var oldest = await UploadSinglePartAsync(client, matchId);
        factory.Time.Advance(TimeSpan.FromMinutes(1));
        var later = await UploadSinglePartAsync(client, matchId);
        await Seed.ExecuteAsync(factory, $"""
            CREATE FUNCTION app.fail_oldest_upload_cleanup() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE check_violation USING MESSAGE = 'Simulated failure recording upload cleanup';
            END;
            $$;
            CREATE TRIGGER fail_oldest_upload_cleanup BEFORE UPDATE ON app.upload_session
                FOR EACH ROW WHEN (OLD.id = '{oldest}' AND OLD.cleanup_pending AND NOT NEW.cleanup_pending)
                EXECUTE FUNCTION app.fail_oldest_upload_cleanup();
            """);

        using var cleanup = ActivatorUtilities.CreateInstance<AbandonedUploadCleanup>(
            factory.Services, new FakeTimeProvider(factory.Time.GetUtcNow().AddHours(25)));
        var cancellation = TestContext.Current.CancellationToken;

        Assert.Equal(1, await cleanup.RunOnceAsync(cancellation));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT status = 'aborted' AND cleanup_pending FROM app.upload_session WHERE id = @oldest", new { oldest }));
        Assert.True(await Seed.QueryAsync<bool>(factory,
            "SELECT status = 'aborted' AND NOT cleanup_pending FROM app.upload_session WHERE id = @later", new { later }));

        await Seed.ExecuteAsync(factory, "DROP TRIGGER fail_oldest_upload_cleanup ON app.upload_session");
        Assert.Equal(1, await cleanup.RunOnceAsync(cancellation));
        Assert.Equal(0, await cleanup.RunOnceAsync(cancellation));
    }

    [Fact]
    public async Task Cancellation_winning_the_row_prevents_in_flight_completion_from_materializing_an_object()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var uploadId = await UploadSinglePartAsync(client, matchId);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var cancellation = TestContext.Current.CancellationToken;
        Task<HttpResponseMessage>? completing = null;
        var (key, materialized) = await database.WriteAsync(async session =>
        {
            var aborted = await new AbortUploadSessionCommand(uploadId, factory.Time.GetUtcNow(), null).ExecuteAsync(session, cancellation);
            Assert.NotNull(aborted);
            completing = client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");

            // Hold the abort uncommitted until completion is waiting for the same row.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await WaitForUploadLockAsync(factory, completing, timeout.Token);

            return (aborted.TargetKey, await store.GetInfoAsync(aborted.TargetKey, cancellation));
        }, cancellation);

        using var response = await completing!;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null(materialized);
        await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(cancellation);
        Assert.Null(await store.GetInfoAsync(key, cancellation));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
    }

    [Fact]
    public async Task Cancelling_removes_an_object_left_by_a_rolled_back_completion()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        using var scope = factory.Services.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var cancellation = TestContext.Current.CancellationToken;
        var uploadId = await UploadSinglePartAsync(client, matchId);
        var key = (await uploads.GetAsync(uploadId, cancellation))!.Value.Session.TargetKey;

        await Assert.ThrowsAsync<InvalidOperationException>(() => uploads.CompleteAsync(
            uploadId, (_, _, _) => throw new InvalidOperationException("Simulated failure recording the completed video."), cancellation));
        Assert.NotNull(await store.GetInfoAsync(key, cancellation));

        using var cancelled = await client.SendAsync(HttpMethod.Delete, $"/matches/{matchId}/videos/uploads/{uploadId}");
        using var again = await client.SendAsync(HttpMethod.Delete, $"/matches/{matchId}/videos/uploads/{uploadId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Null(await store.GetInfoAsync(key, cancellation));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
    }

    private static async Task WaitForUploadLockAsync(PlatformFactory factory, Task request, CancellationToken cancellationToken)
    {
        while (!await Seed.QueryAsync<bool>(factory, """
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query LIKE '%FROM app.upload_session%FOR NO KEY UPDATE%')
            """))
        {
            Assert.False(request.IsCompleted, "The request completed while another request held the upload session.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }
    }

    private static async Task AssertCompletedContentAsync(PlatformFactory factory, HttpResponseMessage completed, byte[] expected)
    {
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var key = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        Assert.Equal(expected, await ReadObjectAsync(factory, key));
    }

    private static async Task<Guid> UploadSinglePartAsync(ClientSession client, Guid matchId)
    {
        var uploadId = (await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 10L, contentType = "video/x-matroska" })))
            .GetProperty("uploadId").GetGuid();
        using var part = await client.PutPartAsync(matchId, uploadId, 1, Bytes(10, 1));
        Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        return uploadId;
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
