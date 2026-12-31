using System.Net;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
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
        Assert.Equal(completed.Headers.Location, again.Headers.Location);
        Assert.Equal("pending", (await ManagementSession.JsonAsync(again)).GetProperty("inspectionState").GetString());
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
        Assert.Equal("pending", await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        var closed = await client.PutPartAsync(matchId, uploadId, 2, second);
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Contains("Nothing more needs to be sent", (await ManagementSession.JsonAsync(closed)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        var missing = await client.GetAsync($"/matches/{matchId}/videos/uploads/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Start a new upload", (await ManagementSession.JsonAsync(missing)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var sourceKey = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        var stored = await ReadObjectAsync(factory, sourceKey);
        Assert.Equal(first.Concat(second), stored);
    }

    [Fact]
    public async Task Out_of_sync_parts_can_be_resent_without_publishing_a_video()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        var uploadId = (await ManagementSession.JsonAsync(await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 10L, contentType = "video/x-matroska" })))
            .GetProperty("uploadId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, Bytes(10, 1))).StatusCode);
        var storedUpload = await factory.Services.GetRequiredService<UploadSessionService>().GetAsync(uploadId, TestContext.Current.CancellationToken);
        Assert.NotNull(storedUpload);
        var session = storedUpload.Value.Session;
        var store = await MediaSeed.StoreAsync(factory);
        using var replacement = new MemoryStream(Bytes(10, 2));
        await store.UploadPartAsync(session.TargetKey, session.S3UploadId, 1, replacement, 10, TestContext.Current.CancellationToken);

        var path = $"/matches/{matchId}/videos/uploads/{uploadId}/complete";
        var incomplete = await client.SendAsync(HttpMethod.Post, path);
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        Assert.Equal([1], (await ManagementSession.JsonAsync(incomplete)).GetProperty("partsToResend").EnumerateArray().Select(p => p.GetInt32()));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, Bytes(10, 2))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(HttpMethod.Post, path)).StatusCode);
    }

    [Fact]
    public async Task Large_uploads_keep_managed_memory_bounded_as_parts_stream()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await CoachWithMatchAsync(factory);
        using var _ = client;
        const int partCount = 24;
        var uploads = $"/matches/{matchId}/videos/uploads";
        var created = await client.SendAsync(HttpMethod.Post, uploads, new
        {
            fileName = "game.mkv",
            sizeBytes = partCount * PartSize,
            contentType = "video/x-matroska",
        });
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = baseline;
        for (var part = 1; part <= partCount; part++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"{ClientSession.Prefix}{uploads}/{uploadId}/parts/{part}")
            {
                Content = new StreamContent(new MediaReadTests.PatternStream(PartSize, () => peak = Math.Max(peak, GC.GetTotalMemory(false)))),
            };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var response = await client.Client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        Assert.True(peak - baseline < 96L * 1024 * 1024, $"Managed memory grew by {(peak - baseline) / (1024 * 1024):N0} MiB during upload.");
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(HttpMethod.Post, $"{uploads}/{uploadId}/complete")).StatusCode);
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
