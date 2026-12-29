using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Media administration: deleting a video removes it everywhere, archiving a match only hides it (FR-026).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Administrator_deletes_a_video_and_its_stored_objects()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var client = await ClientSession.SignInAsync(factory, coach);
        var store = factory.Services.GetRequiredService<ObjectStore>();

        var list = await administrator.GetAsync($"/videos?videoId={video.Id}");
        await _contract.AssertMatchesAsync(list);
        var listed = Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal("Home game", listed.GetProperty("matchTitle").GetString());
        Assert.Equal("Under 12", listed.GetProperty("teamName").GetString());
        var version = listed.GetProperty("version").GetInt32();
        var receiptPath = $"/videos/{video.Id}/deletion";
        var before = await administrator.GetAsync(receiptPath);
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        await _contract.AssertMatchesAsync(before);

        var missing = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}");
        var stale = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        await _contract.AssertMatchesAsync(stale);

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        await _contract.AssertMatchesAsync(deleted);
        Assert.NotNull(deleted.Headers.Location);
        var receipt = await administrator.GetAsync(receiptPath);
        Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);
        await _contract.AssertMatchesAsync(receipt);
        Assert.Equal((await ManagementSession.JsonAsync(deleted)).GetProperty("id").GetGuid(),
            (await ManagementSession.JsonAsync(receipt)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray());
        await AssertCleanupAsync(administrator, factory, deleted.Headers.Location, 2);
        Assert.Null(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));

        var again = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task An_unavailable_store_leaves_cleanup_retrying_without_restoring_coach_access()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() });
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var client = await ClientSession.SignInAsync(factory, coach);
        await relay.StopAsync();

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var pending = await ManagementSession.JsonAsync(deleted);
        Assert.True(pending.GetProperty("discovering").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        var id = pending.GetProperty("id").GetGuid();
        for (var i = 0; i < 120; i++)
        {
            factory.Time.Advance(TimeSpan.FromSeconds(5));
            var status = await administrator.GetAsync($"/media-deletions/{id}");
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var progress = await ManagementSession.JsonAsync(status);
            if (progress.GetProperty("status").GetString() == "retrying")
            {
                await _contract.AssertMatchesAsync(status);
                Assert.Equal(2, progress.GetProperty("totalObjects").GetInt32());
                Assert.Equal(2, progress.GetProperty("remainingObjects").GetInt32());
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail("The media deletion did not report the storage outage.");
    }

    [Fact]
    public async Task Coaches_cannot_use_media_administration()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var session = await ManagementSession.SignInAsync(factory, coach);

        var list = await session.GetAsync("/videos");
        var delete = await session.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.NotNull(await factory.Services.GetRequiredService<ObjectStore>().GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Archiving_a_match_hides_its_media_without_deleting_it()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var client = await ClientSession.SignInAsync(factory, coach);

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/archive", ifMatch: 1)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/matches/{matchId}/videos")).StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video WHERE deleted_at IS NOT NULL"));
        Assert.NotNull(await factory.Services.GetRequiredService<ObjectStore>().GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(
        postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });

    private static Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory) =>
        Media.UploadSessionTests.CoachAndMatchAsync(factory);

    internal static async Task AssertCleanupAsync(ManagementSession administrator, PlatformFactory factory, Uri location, int total)
    {
        var path = location.OriginalString["/api/management/v1".Length..];
        var cancellationToken = TestContext.Current.CancellationToken;
        for (var i = 0; i < 50; i++)
        {
            factory.Time.Advance(TimeSpan.FromSeconds(5));
            var response = await administrator.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await _contract.AssertMatchesAsync(response);
            var status = await ManagementSession.JsonAsync(response);
            if (status.GetProperty("status").GetString() == "completed")
            {
                Assert.Equal(total, status.GetProperty("totalObjects").GetInt32());
                Assert.Equal(0, status.GetProperty("remainingObjects").GetInt32());
                Assert.False(status.GetProperty("discovering").GetBoolean());
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }

        Assert.Fail("The media deletion did not complete.");
    }
}
