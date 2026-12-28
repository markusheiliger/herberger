using System.Net;
using Amazon.Runtime;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Herberger.Platform.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Media administration: deleting a video removes it everywhere, archiving a match only hides it (FR-026).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;
    private static readonly byte[] _overlay = [4, 5, 6];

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

        using var exact = await administrator.GetAsync($"/videos?videoId={video.Id}&limit=1");
        await _contract.AssertMatchesAsync(exact);
        Assert.Equal(video.Id, Assert.Single((await ManagementSession.JsonAsync(exact)).GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid());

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
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);

        await WaitForDeletionAsync(store, video.SourceKey);
        await WaitForDeletionAsync(store, video.PlaybackKey);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray());
        using var removed = await administrator.GetAsync($"/videos?videoId={video.Id}&limit=1");
        await _contract.AssertMatchesAsync(removed);
        Assert.Empty((await ManagementSession.JsonAsync(removed)).GetProperty("items").EnumerateArray());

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
        var (analysisId, overlayId, overlayKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);
        var detectionJobId = Guid.NewGuid();
        var managerId = await Seed.QueryAsync<Guid>(factory, """
            SELECT ja.manager_id FROM app.artifact ar
            JOIN app.job_attempt ja ON ja.id = ar.job_attempt_id
            WHERE ar.id = @overlayId
            """, new { overlayId });
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
            VALUES (@detectionJobId, @analysisId, 'detection', 2, 4096, false, 'available', @now);
            """, new { detectionJobId, analysisId, now = PlatformFactory.Start });
        var detections = "{}"u8.ToArray();
        var (detectionsId, detectionsKey) = await SeedCompletedArtifactAsync(
            factory, store, analysisId, detectionJobId, managerId, "detection-results", "application/json", detections);
        var analysisPath = $"/analyses/{analysisId}";
        var listPath = $"/matches/{matchId}/analyses";
        var artifacts = new[] { (Id: detectionsId, Key: detectionsKey, Bytes: detections), (Id: overlayId, Key: overlayKey, Bytes: _overlay) };

        using var listed = await client.GetAsync(listPath);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal(analysisId, Assert.Single((await ManagementSession.JsonAsync(listed)).GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid());
        using var detail = await client.GetAsync(analysisPath);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        foreach (var artifact in artifacts)
        {
            using var response = await client.GetAsync($"/artifacts/{artifact.Id}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(artifact.Bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        var version = Assert.Single((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray())
            .GetProperty("version").GetInt32();
        using var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var operation = await ManagementSession.JsonAsync(deleted);
        var cleanupPath = $"/media-deletions/{operation.GetProperty("id").GetGuid()}";

        using var hiddenDetail = await client.GetAsync(analysisPath);
        Assert.Equal(HttpStatusCode.NotFound, hiddenDetail.StatusCode);
        using var hiddenList = await client.GetAsync(listPath);
        Assert.Equal(HttpStatusCode.OK, hiddenList.StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(hiddenList)).GetProperty("items").EnumerateArray());
        foreach (var artifact in artifacts)
        {
            using var hidden = await client.GetAsync($"/artifacts/{artifact.Id}");
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.True(await Seed.QueryAsync<bool>(factory,
                "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId = artifact.Id }));
        }

        await AnalysisDriver.WaitForAsync(async () =>
            (await ReadCleanupAsync(administrator, cleanupPath)).GetProperty("status").GetString() == "completed");
        foreach (var artifact in artifacts)
        {
            Assert.Null(await store.GetInfoAsync(artifact.Key, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Late_rendition_cleanup_survives_storage_failure_cancellation_and_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        SeededMember coach;
        SeededMember administrator;
        Guid videoId;
        string playbackKey;
        string cleanupPath = string.Empty;
        await using var provisioned = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var failure = new StorageRequestFailure(request => request.Method == HttpMethod.Delete
            && request.RequestUri?.AbsolutePath.EndsWith("/playback.mp4", StringComparison.Ordinal) == true,
            HttpStatusCode.Forbidden, "AccessDenied", includeObjectPath: true);
        using var logs = DiagnosticLogs.Create();
        await using (var before = new PlatformFactory(provisioned.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Media:CleanupEnabled"] = "false" },
            services =>
            {
                services.AddSingleton<HttpClientFactory>(failure);
                DiagnosticLogs.Capture(services, logs);
            }))
        {
            dependencies = before.Dependencies;
            Guid matchId;
            (coach, matchId) = await CoachAndMatchAsync(before);
            var video = await MediaSeed.AcceptedVideoAsync(before, matchId, coach.Id, [1, 2, 3]);
            videoId = video.Id;
            playbackKey = MediaIntakeWorkflow.PlaybackKey(videoId);
            administrator = await Seed.MemberAsync(before, "Ada Admin", true);
            using var admin = await ManagementSession.SignInAsync(before, administrator);
            var services = before.Services;
            var database = services.GetRequiredService<PlatformDatabase>();
            var liveStore = services.GetRequiredService<ObjectStore>();
            var worker = ActivatorUtilities.CreateInstance<MediaCleanupService>(services);
            var version = await Seed.QueryAsync<int>(before, "SELECT version FROM app.video WHERE id = @videoId", new { videoId });
            await database.WriteAsync(async session =>
            {
                await MediaCleanupQueue.LockObjectAsync(session, playbackKey, ct);
                using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{videoId}", ifMatch: version);
                Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
                await _contract.AssertMatchesAsync(deleted);
                var operation = await ManagementSession.JsonAsync(deleted);
                cleanupPath = $"/media-deletions/{operation.GetProperty("id").GetGuid()}";
                Assert.Equal(ManagementSession.Prefix + cleanupPath, deleted.Headers.Location?.OriginalString);
                Assert.Equal("pending", operation.GetProperty("status").GetString());
                await worker.SweepAsync(ct);
                using var late = new MemoryStream([1, 2, 3]);
                await liveStore.PutAsync(playbackKey, late, "video/mp4", ct);
            }, ct);

            using var coachClient = await ClientSession.SignInAsync(before, coach);
            Assert.Equal(HttpStatusCode.NotFound, (await coachClient.GetAsync($"/videos/{videoId}/playback")).StatusCode);
            Assert.NotNull(await liveStore.GetInfoAsync(playbackKey, ct));
            var pending = await ReadCleanupAsync(admin, cleanupPath);
            Assert.Equal("pending", pending.GetProperty("status").GetString());
            Assert.Equal(1, pending.GetProperty("remainingObjects").GetInt32());

            before.Time.Advance(TimeSpan.FromSeconds(1));
            failure.FailRequests();
            await worker.SweepAsync(ct);
            Assert.Contains(logs.Entries, entry => entry.Contains("Media object cleanup failed", StringComparison.Ordinal)
                && entry.Contains("HTTP 403", StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains(playbackKey, StringComparison.Ordinal)
                || entry.Contains("private storage diagnostic", StringComparison.Ordinal));
            var retrying = await ReadCleanupAsync(admin, cleanupPath);
            Assert.Equal("retrying", retrying.GetProperty("status").GetString());
            Assert.Equal(1, retrying.GetProperty("remainingObjects").GetInt32());
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT not_before > @now FROM app.media_cleanup WHERE object_key = @playbackKey",
                new { now = before.Time.GetUtcNow(), playbackKey }));
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.SweepAsync(cancelled.Token));
        }

        await using var after = new PlatformFactory(dependencies);
        after.Time.Advance(TimeSpan.FromSeconds(31));
        using var client = await ClientSession.SignInAsync(after, coach);
        using var hidden = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        await WaitForDeletionAsync(after.Services.GetRequiredService<ObjectStore>(), playbackKey);
        using var restartedAdmin = await ManagementSession.SignInAsync(after, administrator);
        await AnalysisDriver.WaitForAsync(async () =>
            (await ReadCleanupAsync(restartedAdmin, cleanupPath)).GetProperty("status").GetString() == "completed");
        Assert.Equal(0, (await ReadCleanupAsync(restartedAdmin, cleanupPath)).GetProperty("remainingObjects").GetInt32());
    }

    [Fact]
    public async Task Video_deletion_discovers_completed_uploads_in_batches_and_resumes_after_a_retry_and_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        const int uploadCount = 30;
        var keys = Enumerable.Range(1, uploadCount).Select(i => $"artifacts/staged-{i}").ToArray();
        var config = new Dictionary<string, string?> { ["Herberger:Media:CleanupEnabled"] = "false" };
        PlatformDependencies dependencies;
        SeededMember administrator;
        string cleanupPath;
        string artifactKey;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), config))
        {
            dependencies = before.Dependencies;
            var (coach, match) = await CoachAndMatchAsync(before);
            administrator = await Seed.MemberAsync(before, "Ada Admin", true);
            using var admin = await ManagementSession.SignInAsync(before, administrator);
            var video = await MediaSeed.AcceptedVideoAsync(before, match, coach.Id, [1, 2, 3]);
            var liveStore = await MediaSeed.StoreAsync(before);
            var (analysisId, artifactId, overlayKey) = await CompletedAnalysisAsync(before, liveStore, video.Id, coach.Id, administrator.Id);
            artifactKey = overlayKey;
            foreach (var key in keys)
            {
                using var content = new MemoryStream([1, 2, 3]);
                await liveStore.PutAsync(key, content, "video/mp4", ct);
            }

            await Seed.ExecuteAsync(before, """
                INSERT INTO app.upload_session (id, purpose, owner_job_attempt_id, file_name, content_type, target_key,
                    s3_upload_id, declared_size, part_size, part_count, status, created_at, last_activity_at)
                SELECT gen_random_uuid(), 'artifact', ar.job_attempt_id, 'result.mp4', 'video/mp4', key,
                    gen_random_uuid()::text, 3, 3, 1, 'completed', @now, @now
                FROM app.artifact ar CROSS JOIN unnest(@keys) key WHERE ar.id = @artifactId;
                """, new { artifactId, keys = keys.Append(overlayKey).ToArray(), now = PlatformFactory.Start });

            using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            cleanupPath = $"/media-deletions/{(await ManagementSession.JsonAsync(deleted)).GetProperty("id").GetGuid()}";
            using var client = await ClientSession.SignInAsync(before, coach);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/analyses/{analysisId}")).StatusCode);
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));

            using var unavailable = new ObjectStore(Options.Create(new ObjectStoreOptions
            {
                Endpoint = dependencies.ObjectStoreEndpoint,
                Bucket = dependencies.Bucket,
                AccessKey = "synthetic-invalid-key",
                SecretKey = "synthetic-invalid-secret",
            }), before.Time);
            var services = before.Services;
            var worker = new MediaCleanupService(services.GetRequiredService<PlatformDatabase>(),
                services.GetRequiredService<PlatformReadiness>(), unavailable, services.GetRequiredService<IConfiguration>(),
                before.Time, NullLogger<MediaCleanupService>.Instance);
            await worker.SweepAsync(ct);
            var progress = await ReadCleanupAsync(admin, cleanupPath);
            Assert.Equal("retrying", progress.GetProperty("status").GetString());
            Assert.Equal(7, await Seed.QueryAsync<int>(before,
                "SELECT count(*)::int FROM app.upload_session WHERE cleanup_deletion_id IS NOT NULL"));
        }

        await using var after = new PlatformFactory(dependencies);
        after.Time.Advance(TimeSpan.FromSeconds(31));
        using var restartedAdmin = await ManagementSession.SignInAsync(after, administrator);
        await AnalysisDriver.WaitForAsync(async () =>
            (await ReadCleanupAsync(restartedAdmin, cleanupPath)).GetProperty("status").GetString() == "completed");
        var completed = await ReadCleanupAsync(restartedAdmin, cleanupPath);
        Assert.Equal(uploadCount + 3, completed.GetProperty("totalObjects").GetInt32());
        Assert.Equal(0, completed.GetProperty("remainingObjects").GetInt32());
        var store = after.Services.GetRequiredService<ObjectStore>();
        foreach (var key in keys.Append(artifactKey))
        {
            Assert.Null(await store.GetInfoAsync(key, ct));
        }
    }

    private static async Task<System.Text.Json.JsonElement> ReadCleanupAsync(ManagementSession admin, string path)
    {
        using var response = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        return await ManagementSession.JsonAsync(response);
    }

    [Fact]
    public async Task Stalled_media_delete_is_retried_after_restart_without_blocking_the_next_object()
    {
        var ct = TestContext.Current.CancellationToken;
        const string stalledKey = "media/stalled";
        const string nextKey = "media/subsequent";
        var settings = new Dictionary<string, string?> { ["Herberger:Media:CleanupEnabled"] = "false" };
        var pause = new StorageRequestPause(request =>
            request.Method == HttpMethod.Delete && request.RequestUri?.AbsolutePath.EndsWith("/" + stalledKey, StringComparison.Ordinal) == true);
        await using var provisioned = await CreateAsync();
        var dependencies = provisioned.Dependencies;
        Guid operationId;
        await using (var before = new PlatformFactory(dependencies, settings, services => services.AddSingleton<HttpClientFactory>(pause)))
        {
            var store = await MediaSeed.StoreAsync(before);
            foreach (var key in new[] { stalledKey, nextKey })
            {
                using var content = new MemoryStream([1, 2, 3]);
                await store.PutAsync(key, content, "video/mp4", ct);
            }

            var services = before.Services;
            var database = services.GetRequiredService<PlatformDatabase>();
            operationId = (await database.WriteAsync(session =>
                MediaCleanupQueue.EnqueueAsync(session, [stalledKey, nextKey], before.Time.GetUtcNow(), ct), ct)).Id;
            var worker = new MediaCleanupService(database, services.GetRequiredService<PlatformReadiness>(), store,
                services.GetRequiredService<IConfiguration>(), before.Time, NullLogger<MediaCleanupService>.Instance);
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
            guard.CancelAfter(TimeSpan.FromSeconds(15));
            pause.Arm();
            var sweep = worker.SweepAsync(guard.Token);
            await pause.Paused.WaitAsync(guard.Token);
            before.Time.Advance(TimeSpan.FromSeconds(5));
            await sweep;
            var progress = await database.ReadAsync(session => MediaCleanupQueue.GetProgressAsync(session, operationId, ct), ct);
            Assert.NotNull(progress);
            Assert.True(progress.Retrying);
            Assert.Equal(1, progress.RemainingObjects);
            Assert.NotNull(await store.GetInfoAsync(stalledKey, ct));
            Assert.Null(await store.GetInfoAsync(nextKey, ct));
        }

        await using var after = new PlatformFactory(dependencies, settings);
        after.Time.Advance(TimeSpan.FromSeconds(35));
        var recovered = await MediaSeed.StoreAsync(after);
        var restarted = after.Services;
        var restartedDatabase = restarted.GetRequiredService<PlatformDatabase>();
        await new MediaCleanupService(restartedDatabase, restarted.GetRequiredService<PlatformReadiness>(), recovered,
            restarted.GetRequiredService<IConfiguration>(), after.Time, NullLogger<MediaCleanupService>.Instance).SweepAsync(ct);
        var completed = await restartedDatabase.ReadAsync(session => MediaCleanupQueue.GetProgressAsync(session, operationId, ct), ct);
        Assert.NotNull(completed);
        Assert.False(completed.Retrying);
        Assert.Equal(0, completed.RemainingObjects);
        Assert.Null(await recovered.GetInfoAsync(stalledKey, ct));
    }

    internal static Task WaitForDeletionAsync(ObjectStore store, string key) =>
        AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(key, TestContext.Current.CancellationToken) is null);

    [Fact]
    public async Task Coaches_cannot_use_media_administration()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var session = await ManagementSession.SignInAsync(factory, coach);

        var list = await session.GetAsync("/videos");
        var delete = await session.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);
        using var progress = await session.GetAsync($"/media-deletions/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, progress.StatusCode);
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
        var (artifactId, objectKey) = await SeedCompletedArtifactAsync(
            factory, store, analysisId, jobId, manager.Id, "overlay-video", "video/mp4", _overlay);
        await Seed.ExecuteAsync(factory, "UPDATE app.analysis SET stage = 'completed' WHERE id = @analysisId", new { analysisId });
        return (analysisId, artifactId, objectKey);
    }

    private static async Task<(Guid ArtifactId, string ObjectKey)> SeedCompletedArtifactAsync(
        PlatformFactory factory, ObjectStore store, Guid analysisId, Guid jobId, Guid managerId, string kind, string contentType, byte[] bytes)
    {
        var attemptId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var objectKey = $"artifacts/{artifactId:N}";
        using var content = new MemoryStream(bytes);
        await store.PutAsync(objectKey, content, contentType, TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            UPDATE app.job SET state = 'succeeded', attempt_count = 1 WHERE id = @jobId;
            INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
            VALUES (@attemptId, @jobId, 1, @managerId, @hash, @now, @now, 'succeeded');
            INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
            VALUES (@artifactId, @analysisId, @attemptId, @kind, @objectKey, @contentType, @size, @now);
            """,
            new { analysisId, jobId, attemptId, managerId, hash = Guid.NewGuid().ToByteArray(), artifactId, objectKey, kind, contentType, size = bytes.LongLength, now = PlatformFactory.Start });
        return (artifactId, objectKey);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(
        postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });

    private static Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory) =>
        Media.UploadSessionTests.CoachAndMatchAsync(factory);
}
