using System.Net;
using Amazon.S3;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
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
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutPartAsync(matchId, uploadId, 2, second)).StatusCode);

        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        var stored = await ReadObjectAsync(factory, sourceKey);
        Assert.Equal(first.Concat(second), stored);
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

            // Hold the abort uncommitted until completion has read "open" and is waiting to update the same row.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while (!await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock'
                      AND query LIKE '%SET status = ''completed'', result_id%')
                """))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }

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
