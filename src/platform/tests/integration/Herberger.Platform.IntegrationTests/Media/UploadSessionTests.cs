using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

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
        using var closed = await client.PutPartAsync(matchId, uploadId, 2, second);
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Contains("Nothing more needs to be sent", (await ManagementSession.JsonAsync(closed)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        using var missing = await client.GetAsync($"/matches/{matchId}/videos/uploads/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Check the address", (await ManagementSession.JsonAsync(missing)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        await Seed.ExecuteAsync(factory, "UPDATE app.upload_session SET last_activity_at = @old WHERE id = @uploadId",
            new { uploadId, old = PlatformFactory.Start.AddDays(-2) });
        Assert.Equal(0, await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(TestContext.Current.CancellationToken));
        var stored = await ReadObjectAsync(factory, sourceKey);
        Assert.Equal(first.Concat(second), stored);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancel_or_expiry_removes_an_object_finalized_before_database_rollback(bool expire)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var coach = client;
        var route = $"/matches/{matchId}/videos/uploads";
        using var created = await coach.SendAsync(HttpMethod.Post, route,
            new { fileName = "rollback.mkv", sizeBytes = 4L, contentType = "video/x-matroska" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        using var part = await coach.PutPartAsync(matchId, id, 1, [1, 2, 3, 4]);
        Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);

        using var scope = factory.Services.CreateScope();
        var uploads = scope.ServiceProvider.GetRequiredService<UploadSessionService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uploads.CompleteAsync(id, (_, _, _) => throw new InvalidOperationException("Injected result write failure"), ct));
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        Assert.NotNull(await store.GetInfoAsync(key, ct));
        Assert.Equal("open", (await uploads.GetAsync(id, ct))?.Session.Status);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.video"));

        if (expire)
        {
            await Seed.ExecuteAsync(factory, "UPDATE app.upload_session SET last_activity_at = @old WHERE id = @id",
                new { id, old = PlatformFactory.Start.AddDays(-2) });
            Assert.Equal(1, await factory.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct));
        }
        else
        {
            using var cancelled = await coach.SendAsync(HttpMethod.Delete, $"{route}/{id}");
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }

        Assert.Null(await store.GetInfoAsync(key, ct));
        using var retry = await coach.SendAsync(HttpMethod.Post, $"{route}/{id}/complete");
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.video"));
    }

    [Fact]
    public async Task Overlapping_replacements_wait_for_the_upload_lock_and_record_the_stored_part()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var coach = client;
        var route = $"/matches/{matchId}/videos/uploads";
        using var created = await coach.SendAsync(HttpMethod.Post, route,
            new { fileName = "overlap.mkv", sizeBytes = 4L, contentType = "video/x-matroska" });
        var id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var multipart = await Seed.QueryAsync<(string Key, string UploadId)>(factory,
            "SELECT target_key, s3_upload_id FROM app.upload_session WHERE id = @id", new { id });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var rowLock = connection.CreateCommand();
        rowLock.Transaction = transaction;
        rowLock.CommandText = "SELECT id FROM app.upload_session FOR UPDATE";
        await rowLock.ExecuteScalarAsync(ct);

        var first = coach.PutPartAsync(matchId, id, 1, [1, 2, 3, 4]);
        await WaitForBlockedWritesAsync(1);
        var replacement = new byte[] { 5, 6, 7, 8 };
        var second = coach.PutPartAsync(matchId, id, 1, replacement);
        await WaitForBlockedWritesAsync(2);
        Assert.Empty(await store.ListMultipartPartsAsync(multipart.Key, multipart.UploadId, ct));
        await transaction.CommitAsync(ct);
        using var firstResult = await first;
        using var secondResult = await second;
        Assert.Equal(HttpStatusCode.NoContent, firstResult.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, secondResult.StatusCode);
        var stored = Assert.Single(await store.ListMultipartPartsAsync(multipart.Key, multipart.UploadId, ct));
        var recorded = await Seed.QueryAsync<string>(factory,
            "SELECT etag FROM app.upload_part WHERE upload_session_id = @id", new { id });
        Assert.Equal(stored.ETag.Trim('"'), recorded.Trim('"'));

        using var completed = await coach.SendAsync(HttpMethod.Post, $"{route}/{id}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        Assert.Equal(replacement, await ReadObjectAsync(factory, multipart.Key));

        async Task WaitForBlockedWritesAsync(int count)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (await Seed.QueryAsync<int>(factory, """
                    SELECT count(*)::int FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%app.upload_session%'
                    """) < count)
            {
                await Task.Delay(25, timeout.Token);
            }
        }
    }

    [Fact]
    public async Task Completion_recovers_a_replacement_accepted_before_its_database_write_failed()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var coach = client;
        var route = $"/matches/{matchId}/videos/uploads";
        using var created = await coach.SendAsync(HttpMethod.Post, route,
            new { fileName = "interrupted.mkv", sizeBytes = 4L, contentType = "video/x-matroska" });
        var id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        using var first = await coach.PutPartAsync(matchId, id, 1, [1, 2, 3, 4]);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        await Seed.ExecuteAsync(factory, """
                CREATE FUNCTION app.fail_part_write() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'Injected part write failure'; END;
                $$;
                CREATE TRIGGER fail_part_write BEFORE UPDATE ON app.upload_part
                FOR EACH ROW EXECUTE FUNCTION app.fail_part_write();
                """);

        var replacement = new byte[] { 5, 6, 7, 8 };
        using var failed = await coach.PutPartAsync(matchId, id, 1, replacement);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        await Seed.ExecuteAsync(factory, "DROP TRIGGER fail_part_write ON app.upload_part");

        using var completed = await coach.SendAsync(HttpMethod.Post, $"{route}/{id}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });
        Assert.Equal(replacement, await ReadObjectAsync(factory, key));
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_uploads_retry_multipart_cleanup_after_store_loss(bool expired)
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        Guid id;
        (string Key, string UploadId) multipart;
        using var s3 = new AmazonS3Client(RustFsFixture.AccessKey, RustFsFixture.SecretKey, new AmazonS3Config
        {
            ServiceURL = objectStore.Endpoint.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
        });
        await using (var before = await CreateAsync(("Herberger:ObjectStore:Endpoint", relay.Endpoint.ToString())))
        {
            dependencies = before.Dependencies;
            var (client, matchId) = await CoachWithMatchAsync(before);
            using var coach = client;
            var uploads = $"/matches/{matchId}/videos/uploads";
            using var created = await coach.SendAsync(HttpMethod.Post, uploads,
                new { fileName = "partial.mkv", sizeBytes = PartSize + 1, contentType = "video/x-matroska" });
            id = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await coach.PutPartAsync(matchId, id, 2, [1])).StatusCode);
            multipart = await Seed.QueryAsync<(string, string)>(before,
                "SELECT target_key, s3_upload_id FROM app.upload_session WHERE id = @id", new { id });
            Assert.Single((await s3.ListPartsAsync(PartsRequest(), ct)).Parts);

            await relay.StopAsync();
            if (expired)
            {
                await Seed.ExecuteAsync(before, "UPDATE app.upload_session SET last_activity_at = @old WHERE id = @id",
                    new { id, old = PlatformFactory.Start.AddDays(-2) });
                Assert.Equal(0, await before.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct));
            }
            else
            {
                using var cancel = await coach.SendAsync(HttpMethod.Delete, $"{uploads}/{id}");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, cancel.StatusCode);
            }

            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT status = 'aborted' AND multipart_cleanup_pending FROM app.upload_session WHERE id = @id", new { id }));
            using var completed = await coach.SendAsync(HttpMethod.Post, $"{uploads}/{id}/complete");
            Assert.Equal(HttpStatusCode.Conflict, completed.StatusCode);
            Assert.Equal(0L, await Seed.QueryAsync<long>(before, "SELECT count(*) FROM app.video"));
            Assert.Single((await s3.ListPartsAsync(PartsRequest(), ct)).Parts);
        }

        await using var after = new PlatformFactory(dependencies);
        await after.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        Assert.False(await Seed.QueryAsync<bool>(after,
            "SELECT multipart_cleanup_pending FROM app.upload_session WHERE id = @id", new { id }));
        var missing = await Assert.ThrowsAsync<AmazonS3Exception>(() => s3.ListPartsAsync(PartsRequest(), ct));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Null(await after.Services.GetRequiredService<ObjectStore>().GetInfoAsync(multipart.Key, ct));

        ListPartsRequest PartsRequest() => new() { BucketName = dependencies.Bucket, Key = multipart.Key, UploadId = multipart.UploadId };
    }

    [Fact]
    public async Task Full_failing_cleanup_batches_make_way_for_newer_work_and_remain_retryable()
    {
        await using var factory = await CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var cleanup = factory.Services.GetRequiredService<AbandonedUploadCleanup>();
        await cleanup.StopAsync(ct);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var created = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads",
            new { fileName = "newer.mkv", sizeBytes = 4L, contentType = "video/x-matroska" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        using var part = await client.PutPartAsync(matchId, uploadId, 1, [1, 2, 3, 4]);
        Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        var (targetKey, multipartId) = await Seed.QueryAsync<(string, string)>(factory,
            "SELECT target_key, s3_upload_id FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        const string creationKey = "test/newer-upload";
        var creationId = Guid.NewGuid();
        var creationMultipart = await store.CreateMultipartUploadAsync(creationKey, "video/x-matroska", ct);
        var older = PlatformFactory.Start.AddDays(-3);
        var newer = PlatformFactory.Start.AddDays(-2);

        await Seed.ExecuteAsync(factory, """
            UPDATE app.upload_session SET last_activity_at = @newer WHERE id = @uploadId;
            INSERT INTO app.upload_session (id, purpose, owner_member_id, match_id, file_name, content_type,
                target_key, s3_upload_id, declared_size, part_size, part_count, status, created_at, last_activity_at)
            SELECT gen_random_uuid(), 'video', @owner, @matchId, 'older.mkv', 'video/x-matroska',
                'test/older-' || n, @multipartId, 4, 4, 1, 'open', @older, @older
            FROM generate_series(1, 100) n;
            INSERT INTO app.upload_creation (id, object_key, created_at)
            SELECT gen_random_uuid(), 'test/older-creation-' || n, @older FROM generate_series(1, 100) n;
            INSERT INTO app.upload_creation (id, object_key, created_at) VALUES (@creationId, @creationKey, @newer);
            CREATE FUNCTION app.fail_old_upload_cleanup() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Injected old upload cleanup failure'; END;
            $$;
            CREATE TRIGGER fail_old_cleanup BEFORE UPDATE OF status ON app.upload_session FOR EACH ROW
                WHEN (OLD.file_name = 'older.mkv') EXECUTE FUNCTION app.fail_old_upload_cleanup();
            CREATE TRIGGER fail_old_creation_cleanup BEFORE DELETE ON app.upload_creation FOR EACH ROW
                WHEN (OLD.object_key LIKE 'test/older-creation-%') EXECUTE FUNCTION app.fail_old_upload_cleanup();
            """, new { uploadId, owner = coach.Id, matchId, multipartId, creationId, creationKey, older, newer });

        Assert.Equal(0, await cleanup.RunOnceAsync(ct));
        Assert.Single(await store.ListMultipartPartsAsync(targetKey, multipartId, ct));
        Assert.Equal(100L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_session WHERE cleanup_failures = 1"));
        Assert.Equal(100L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_creation WHERE cleanup_failures = 1"));

        Assert.Equal(1, await cleanup.RunOnceAsync(ct));
        using var s3 = new AmazonS3Client(RustFsFixture.AccessKey, RustFsFixture.SecretKey, new AmazonS3Config
        {
            ServiceURL = objectStore.Endpoint.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
        });
        await AssertGoneAsync(targetKey, multipartId);
        await AssertGoneAsync(creationKey, creationMultipart);
        Assert.Equal(100L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_session WHERE status = 'open'"));
        Assert.Equal(100L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_creation"));

        await Seed.ExecuteAsync(factory, """
            DROP TRIGGER fail_old_cleanup ON app.upload_session;
            DROP TRIGGER fail_old_creation_cleanup ON app.upload_creation;
            """);
        Assert.Equal(100, await cleanup.RunOnceAsync(ct));
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_session WHERE status = 'open' OR multipart_cleanup_pending"));
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.upload_creation"));

        async Task AssertGoneAsync(string key, string s3UploadId)
        {
            var missing = await Assert.ThrowsAsync<AmazonS3Exception>(() => s3.ListPartsAsync(new ListPartsRequest
            {
                BucketName = factory.Dependencies.Bucket,
                Key = key,
                UploadId = s3UploadId,
            }, ct));
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Recovery_aborts_a_multipart_upload_whose_session_was_never_committed()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" };
        PlatformDependencies dependencies;
        string orphanKey;
        string activeKey;
        string completedKey;
        string bucket;
        using var s3 = new AmazonS3Client(RustFsFixture.AccessKey, RustFsFixture.SecretKey, new AmazonS3Config
        {
            ServiceURL = objectStore.Endpoint.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
        });
        await using (var before = await CreateAsync())
        {
            dependencies = before.Dependencies;
            bucket = dependencies.Bucket;
            var (client, matchId) = await CoachWithMatchAsync(before);
            using var coach = client;
            var route = $"/matches/{matchId}/videos/uploads";
            var request = new { fileName = "game.mkv", sizeBytes = 4L, contentType = "video/x-matroska" };
            using var open = await coach.SendAsync(HttpMethod.Post, route, request);
            var active = (await ManagementSession.JsonAsync(open)).GetProperty("uploadId").GetGuid();
            activeKey = await Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @active", new { active });
            using var upload = await coach.SendAsync(HttpMethod.Post, route, request);
            var completed = (await ManagementSession.JsonAsync(upload)).GetProperty("uploadId").GetGuid();
            using var part = await coach.PutPartAsync(matchId, completed, 1, [1, 2, 3, 4]);
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
            using var completion = await coach.SendAsync(HttpMethod.Post, $"{route}/{completed}/complete");
            Assert.Equal(HttpStatusCode.Accepted, completion.StatusCode);
            completedKey = await Seed.QueryAsync<string>(before, "SELECT target_key FROM app.upload_session WHERE id = @completed", new { completed });

            await Seed.ExecuteAsync(before, """
                CREATE FUNCTION app.fail_upload_insert() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'Injected upload session write failure'; END;
                $$;
                CREATE TRIGGER fail_upload_insert BEFORE INSERT ON app.upload_session
                FOR EACH ROW EXECUTE FUNCTION app.fail_upload_insert();
                """);
            using var interrupted = await coach.SendAsync(HttpMethod.Post, route, request);
            Assert.Equal(HttpStatusCode.InternalServerError, interrupted.StatusCode);
            orphanKey = await Seed.QueryAsync<string>(before, "SELECT object_key FROM app.upload_creation");
            Assert.Single(await UploadsForAsync(orphanKey));
            Assert.Equal(0L, await Seed.QueryAsync<long>(before,
                "SELECT count(*) FROM app.upload_session WHERE target_key = @orphanKey", new { orphanKey }));
            await before.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
            Assert.Single(await UploadsForAsync(orphanKey));
            await Seed.ExecuteAsync(before, "UPDATE app.upload_creation SET created_at = @old",
                new { old = PlatformFactory.Start.AddDays(-2) });
        }

        await using var after = new PlatformFactory(dependencies, settings);
        await after.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (await Seed.QueryAsync<long>(after, "SELECT count(*) FROM app.upload_creation") != 0)
        {
            await Task.Delay(25, timeout.Token);
        }

        Assert.Empty(await UploadsForAsync(orphanKey));
        Assert.Single(await UploadsForAsync(activeKey));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await ReadObjectAsync(after, completedKey));

        async Task<IReadOnlyList<MultipartUpload>> UploadsForAsync(string key)
        {
            var response = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Prefix = key }, ct);
            return response.MultipartUploads ?? [];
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
