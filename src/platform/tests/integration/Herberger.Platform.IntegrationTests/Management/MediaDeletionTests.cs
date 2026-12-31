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
        await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [4, 5, 6]);

        var list = await administrator.GetAsync($"/videos?videoId={video.Id}");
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
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Single((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos"))).GetProperty("items").EnumerateArray());
        Assert.Single((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray());

        await WaitForStatusAsync(factory, administrator, deleted, "completed", 2);
        Assert.Null(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));

        var again = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_video_removes_its_analysis_results_for_coaches_and_from_the_store()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?>
            {
                ["Herberger:Workflows:Enabled"] = "false",
                ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString(),
            });
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var store = await MediaSeed.StoreAsync(factory);
        var (analysisId, artifactId, attemptId, overlayKey, logKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/artifacts/{artifactId}")).StatusCode);

        var version = Assert.Single((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray())
            .GetProperty("version").GetInt32();
        relay.Pause();
        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var retrying = await WaitForStatusAsync(factory, administrator, deleted, "retrying", 4);
        Assert.Equal(4, retrying.GetProperty("remainingObjects").GetInt32());
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.job_attempt_event WHERE attempt_id = @attemptId", new { attemptId }));

        await factory.DisposeAsync();
        relay.Resume();
        await using var restarted = new PlatformFactory(factory.Dependencies, new Dictionary<string, string?>
        {
            ["Herberger:Workflows:Enabled"] = "false",
            ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString(),
        });
        using var restartedAdministrator = await ManagementSession.SignInAsync(restarted, admin);
        using var restartedCoach = await ClientSession.SignInAsync(restarted, coach);
        store = await MediaSeed.StoreAsync(restarted);
        var completed = await WaitForStatusAsync(restarted, restartedAdministrator, deleted, "completed", 4);
        Assert.False(completed.GetProperty("discovering").GetBoolean());
        Assert.Equal(0, completed.GetProperty("remainingObjects").GetInt32());
        Assert.Null(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(logKey, TestContext.Current.CancellationToken));
        Assert.Equal(0, await Seed.QueryAsync<int>(restarted, "SELECT count(*)::int FROM app.job_attempt_event WHERE attempt_id = @attemptId", new { attemptId }));
        Assert.Equal(0, await Seed.QueryAsync<int>(restarted, "SELECT count(*)::int FROM app.job_attempt_rejection WHERE attempt_id = @attemptId", new { attemptId }));
        Assert.Equal(HttpStatusCode.NotFound, (await restartedCoach.GetAsync($"/artifacts/{artifactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await restartedCoach.GetAsync($"/analyses/{analysisId}")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await restartedCoach.GetAsync($"/matches/{matchId}/analyses"))).GetProperty("items").EnumerateArray());
        Assert.True(await Seed.QueryAsync<bool>(restarted, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));
    }

    [Fact]
    public async Task Deleting_a_single_artifact_leaves_the_video_and_job_log_in_storage()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        var store = await MediaSeed.StoreAsync(factory);
        var (_, artifactId, attemptId, overlayKey, logKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/artifacts/{artifactId}", ifMatch: 1);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);

        await WaitForStatusAsync(factory, administrator, deleted, "completed", 1);
        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(logKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.job_attempt_event WHERE attempt_id = @attemptId", new { attemptId }));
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
    public async Task Team_archive_and_member_revocation_never_queue_media_removal()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @matchId", new { matchId });
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var client = await ClientSession.SignInAsync(factory, coach);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);

        var archived = await administrator.SendAsync(HttpMethod.Post, $"/teams/{teamId}/archive", ifMatch: 1);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);

        using var member = await administrator.GetAsync($"/members/{coach.Id}");
        Assert.Equal(HttpStatusCode.OK, member.StatusCode);
        var memberVersion = (await ManagementSession.JsonAsync(member)).GetProperty("version").GetInt32();
        var revoked = await administrator.SendAsync(HttpMethod.Post, $"/members/{coach.Id}/revoke", ifMatch: memberVersion);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.media_deletion"));
        var store = await MediaSeed.StoreAsync(factory);
        Assert.NotNull(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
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

    /// <summary>A completed analysis of the video with a stored overlay video artifact.</summary>
    private static async Task<(Guid AnalysisId, Guid ArtifactId, Guid AttemptId, string ObjectKey, string LogKey)> CompletedAnalysisAsync(
        PlatformFactory factory, ObjectStore store, Guid videoId, Guid coachId, Guid administratorId)
    {
        var manager = await StaffSeed.ManagerAsync(factory, administratorId);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, videoId, coachId, kind: "render");
        var attemptId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var objectKey = $"artifacts/{artifactId:N}";
        var logKey = $"logs/{attemptId:N}";
        await store.PutAsync(objectKey, new MemoryStream([4, 5, 6]), "video/mp4", TestContext.Current.CancellationToken);
        await store.PutAsync(logKey, new MemoryStream([7, 8, 9]), "text/plain", TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            UPDATE app.analysis SET stage = 'completed' WHERE id = @analysisId;
            UPDATE app.job SET state = 'succeeded' WHERE id = @jobId;
            INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result, log_object_key, log_size_bytes)
            VALUES (@attemptId, @jobId, 1, @managerId, @hash, @now, @now, 'succeeded', @logKey, 3);
            INSERT INTO app.job_attempt_event (attempt_id, kind, occurred_at) VALUES (@attemptId, 'claimed', @now);
            INSERT INTO app.job_attempt_rejection (attempt_id, error_type, count, first_at, last_at)
            VALUES (@attemptId, 'https://herberger.app/problems/conflict', 1, @now, @now);
            INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
            VALUES (@artifactId, @analysisId, @attemptId, 'overlay-video', @objectKey, 'video/mp4', 3, @now);
            """,
            new { analysisId, jobId, attemptId, managerId = manager.Id, hash = Guid.NewGuid().ToByteArray(), artifactId, objectKey, logKey, now = PlatformFactory.Start });
        return (analysisId, artifactId, attemptId, objectKey, logKey);
    }

    private static async Task<System.Text.Json.JsonElement> WaitForStatusAsync(
        PlatformFactory factory, ManagementSession administrator, HttpResponseMessage deleted, string status, int total)
    {
        var location = Assert.IsType<Uri>(deleted.Headers.Location, exactMatch: false);
        var path = location.OriginalString["/api/management/v1".Length..];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        string? last;
        do
        {
            var response = await administrator.GetAsync(path);
            await _contract.AssertMatchesAsync(response);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var progress = await ManagementSession.JsonAsync(response);
            last = progress.GetProperty("status").GetString();
            if (last == status)
            {
                Assert.Equal(total, progress.GetProperty("totalObjects").GetInt32());
                return progress;
            }

            factory.Time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        }
        while (!deadline.IsCancellationRequested);
        throw new TimeoutException($"Expected cleanup status {status}, got {last}.");
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(
        postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });

    private static Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory) =>
        Media.UploadSessionTests.CoachAndMatchAsync(factory);
}
