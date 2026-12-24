using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Media administration: deleting a video removes it everywhere, archiving a match only hides it (FR-026).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Videos_can_be_filtered_by_match_across_keyset_pages()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
        var otherMatch = await MediaSeed.MatchAsync(factory, teamId, coach.Id, "Away game");
        var firstVideo = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1]);
        await MediaSeed.AcceptedVideoAsync(factory, otherMatch, coach.Id, [2]);
        var lastVideo = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [3]);
        using var admin = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        var route = $"/videos?matchId={matchId}&limit=1";

        using var first = await admin.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await _contract.AssertMatchesAsync(first);
        var firstPage = await ManagementSession.JsonAsync(first);
        var cursor = Assert.IsType<string>(firstPage.GetProperty("nextCursor").GetString());
        using var second = await admin.GetAsync($"{route}&cursor={Uri.EscapeDataString(cursor)}");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        await _contract.AssertMatchesAsync(second);
        var secondPage = await ManagementSession.JsonAsync(second);
        Assert.Null(secondPage.GetProperty("nextCursor").GetString());
        var ids = new HashSet<Guid>();
        foreach (var page in new[] { firstPage, secondPage })
        {
            var video = Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.Equal(matchId, video.GetProperty("matchId").GetGuid());
            ids.Add(video.GetProperty("id").GetGuid());
        }

        Assert.True(ids.SetEquals([firstVideo.Id, lastVideo.Id]));
        using var invalid = await admin.GetAsync("/videos?matchId=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await _contract.AssertMatchesAsync(invalid);
    }

    [Fact]
    public async Task Administrator_deletes_a_video_and_its_stored_objects()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var client = await ClientSession.SignInAsync(factory, coach);
        var store = factory.Services.GetRequiredService<ObjectStore>();

        var list = await administrator.GetAsync("/videos");
        await _contract.AssertMatchesAsync(list);
        var listed = Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal("Home game", listed.GetProperty("matchTitle").GetString());
        Assert.Equal("Under 12", listed.GetProperty("teamName").GetString());
        var version = listed.GetProperty("version").GetInt32();

        var missing = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}");
        var stale = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        await _contract.AssertMatchesAsync(stale);

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);

        await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken) is null);
        Assert.Null(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray());

        var again = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_video_removes_its_analysis_results_for_coaches_and_from_the_store()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var store = await MediaSeed.StoreAsync(factory);
        var (analysisId, artifactId, overlayKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/artifacts/{artifactId}")).StatusCode);

        var version = Assert.Single((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray())
            .GetProperty("version").GetInt32();
        Assert.Equal(HttpStatusCode.Accepted, (await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version)).StatusCode);

        await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken) is null);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/artifacts/{artifactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/analyses/{analysisId}")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/analyses"))).GetProperty("items").EnumerateArray());
        Assert.True(await Seed.QueryAsync<bool>(factory, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deletion_stays_queued_during_store_loss_and_is_confirmed_after_recovery(bool artifact)
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        var settings = new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" };
        PlatformDependencies dependencies;
        SeededMember admin;
        string statusPath;
        string[] keys;
        var ct = TestContext.Current.CancellationToken;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?>(settings) { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() }))
        {
            dependencies = before.Dependencies;
            var (coach, matchId) = await CoachAndMatchAsync(before);
            admin = await Seed.MemberAsync(before, "Ada Admin", true);
            var video = await MediaSeed.AcceptedVideoAsync(before, matchId, coach.Id, [1, 2, 3]);
            var store = await MediaSeed.StoreAsync(before);
            var (_, artifactId, overlayKey) = await CompletedAnalysisAsync(before, store, video.Id, coach.Id, admin.Id);
            var path = artifact ? $"/artifacts/{artifactId}" : $"/videos/{video.Id}";
            keys = artifact ? [overlayKey] : [overlayKey, video.SourceKey, video.PlaybackKey];
            using var management = await ManagementSession.SignInAsync(before, admin);
            using var client = await ClientSession.SignInAsync(before, coach);
            foreach (var key in keys)
            {
                Assert.NotNull(await store.GetInfoAsync(key, ct));
            }

            relay.StallRequests();
            using var queued = await management.SendAsync(HttpMethod.Delete, path, ifMatch: 1)
                .WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            await _contract.AssertMatchesAsync(queued);
            var deletion = await ManagementSession.JsonAsync(queued);
            Assert.False(deletion.GetProperty("complete").GetBoolean());
            statusPath = $"/media-deletions/{deletion.GetProperty("id").GetGuid()}";
            using var pending = await management.GetAsync(statusPath);
            await _contract.AssertMatchesAsync(pending);
            Assert.False((await ManagementSession.JsonAsync(pending)).GetProperty("complete").GetBoolean());
            using var hidden = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal(keys.Length, await Seed.QueryAsync<int>(before, "SELECT count(*)::int FROM app.media_cleanup"));
            await relay.StopAsync();
        }

        await using var after = new PlatformFactory(dependencies, settings);
        using var recovered = await ManagementSession.SignInAsync(after, admin);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            using var status = await recovered.GetAsync(statusPath);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            await _contract.AssertMatchesAsync(status);
            if ((await ManagementSession.JsonAsync(status)).GetProperty("complete").GetBoolean())
            {
                break;
            }

            await Task.Delay(100, timeout.Token);
        }

        var recoveredStore = await MediaSeed.StoreAsync(after);
        foreach (var key in keys)
        {
            Assert.Null(await recoveredStore.GetInfoAsync(key, ct));
        }
    }

    [Fact]
    public async Task Archiving_a_match_hides_its_media_without_deleting_it()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var client = await ClientSession.SignInAsync(factory, coach);

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/archive")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/matches/{matchId}/videos")).StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video WHERE deleted_at IS NOT NULL"));
        Assert.NotNull(await factory.Services.GetRequiredService<ObjectStore>().GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Revoking_the_uploader_preserves_media_and_archiving_the_team_hides_it()
    {
        await using var factory = await CreateAsync();
        var (uploader, matchId) = await CoachAndMatchAsync(factory);
        var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
        var coach = await Seed.MemberAsync(factory, "Other Coach", false);
        await Seed.ExecuteAsync(
            factory, "INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES (@teamId, @Id, @now)",
            new { teamId, coach.Id, now = PlatformFactory.Start });
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, uploader.Id, [1, 2, 3]);
        using var admin = await ManagementSession.SignInAsync(factory, administrator);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var revokedClient = await ClientSession.SignInAsync(factory, uploader);

        var memberVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.member WHERE id = @Id", new { uploader.Id });
        using var revoke = await admin.SendAsync(HttpMethod.Post, $"/members/{uploader.Id}/revoke", ifMatch: memberVersion);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        await _contract.AssertMatchesAsync(revoke);
        Assert.Equal(HttpStatusCode.Unauthorized, (await revokedClient.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);

        var teamVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
        using var archive = await admin.SendAsync(HttpMethod.Post, $"/teams/{teamId}/archive", ifMatch: teamVersion);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        await _contract.AssertMatchesAsync(archive);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video WHERE id = @Id AND deleted_at IS NULL", new { video.Id }));
        var store = factory.Services.GetRequiredService<ObjectStore>();
        Assert.NotNull(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
    }

    /// <summary>A completed analysis of the video with a stored overlay video artifact.</summary>
    private static async Task<(Guid AnalysisId, Guid ArtifactId, string ObjectKey)> CompletedAnalysisAsync(
        PlatformFactory factory, ObjectStore store, Guid videoId, Guid coachId, Guid administratorId)
    {
        var manager = await StaffSeed.ManagerAsync(factory, administratorId);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, videoId, coachId, kind: "render");
        var attemptId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var objectKey = $"artifacts/{artifactId:N}";
        await store.PutAsync(objectKey, new MemoryStream([4, 5, 6]), "video/mp4", TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            UPDATE app.analysis SET stage = 'completed' WHERE id = @analysisId;
            UPDATE app.job SET state = 'succeeded' WHERE id = @jobId;
            INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
            VALUES (@attemptId, @jobId, 1, @managerId, @hash, @now, @now, 'succeeded');
            INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
            VALUES (@artifactId, @analysisId, @attemptId, 'overlay-video', @objectKey, 'video/mp4', 3, @now);
            """,
            new { analysisId, jobId, attemptId, managerId = manager.Id, hash = Guid.NewGuid().ToByteArray(), artifactId, objectKey, now = PlatformFactory.Start });
        return (analysisId, artifactId, objectKey);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(
        postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });

    private static Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory) =>
        Media.UploadSessionTests.CoachAndMatchAsync(factory);
}
