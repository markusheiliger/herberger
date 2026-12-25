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

        var list = await administrator.GetAsync("/videos");
        await _contract.AssertMatchesAsync(list);
        var listed = Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal("Home game", listed.GetProperty("matchTitle").GetString());
        Assert.Equal("Under 12", listed.GetProperty("teamName").GetString());
        var version = listed.GetProperty("version").GetInt32();

        using var otherMatch = await administrator.GetAsync($"/videos?matchId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.OK, otherMatch.StatusCode);
        await _contract.AssertMatchesAsync(otherMatch);
        Assert.Empty((await ManagementSession.JsonAsync(otherMatch)).GetProperty("items").EnumerateArray());

        var missing = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}");
        var stale = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        await _contract.AssertMatchesAsync(stale);

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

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
        Assert.Equal(HttpStatusCode.NoContent, (await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version)).StatusCode);

        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archiving_a_team_or_revoking_a_member_hides_media_without_deleting_it(bool archiveTeam)
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, coach.Id);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var before = await client.GetAsync($"/videos/{video.Id}");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        var action = archiveTeam ? $"/teams/{teamId}/archive" : $"/members/{coach.Id}/revoke";
        var version = archiveTeam ? 1 : await MembersEndpointsTests.VersionAsync(factory, coach.Id);
        using var changed = await administrator.SendAsync(HttpMethod.Post, action, ifMatch: version);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await _contract.AssertMatchesAsync(changed);

        using var after = await client.GetAsync($"/videos/{video.Id}/playback");
        Assert.Equal(archiveTeam ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized, after.StatusCode);
        using var inventory = await administrator.GetAsync("/videos");
        await _contract.AssertMatchesAsync(inventory);
        var listed = Assert.Single((await ManagementSession.JsonAsync(inventory)).GetProperty("items").EnumerateArray());
        Assert.Equal(video.Id, listed.GetProperty("id").GetGuid());
        var store = factory.Services.GetRequiredService<ObjectStore>();
        Assert.NotNull(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
    }

    /// <summary>A completed analysis of the video with a stored overlay video artifact.</summary>
    internal static async Task<(Guid AnalysisId, Guid ArtifactId, string ObjectKey)> CompletedAnalysisAsync(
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
