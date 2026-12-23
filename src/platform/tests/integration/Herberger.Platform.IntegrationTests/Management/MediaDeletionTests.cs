using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkflowCore.Models;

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

        var missing = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}");
        var stale = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        await _contract.AssertMatchesAsync(stale);

        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.NotNull(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/videos"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray());

        await DrainAsync(factory);
        Assert.Null(await store.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));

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

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/artifacts/{artifactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/analyses/{analysisId}")).StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/matches/{matchId}/analyses"))).GetProperty("items").EnumerateArray());
        Assert.True(await Seed.QueryAsync<bool>(factory, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));
        await DrainAsync(factory);
        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Deleting_a_video_queues_and_removes_more_than_one_batch_of_artifacts_and_unreported_uploads()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        var store = await MediaSeed.StoreAsync(factory);
        var (_, artifactId, overlayKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);
        var cancellation = TestContext.Current.CancellationToken;
        var uploadKeys = Enumerable.Range(1, 101).Select(i => $"artifacts/unreported/{i:D3}").ToArray();
        foreach (var key in uploadKeys)
        {
            using var content = new MemoryStream([4, 5, 6]);
            await store.PutAsync(key, content, "video/mp4", cancellation);
        }

        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.upload_session (
                id, purpose, owner_job_attempt_id, file_name, content_type, target_key, s3_upload_id,
                declared_size, part_size, part_count, status, created_at, last_activity_at)
            SELECT gen_random_uuid(), 'artifact', ar.job_attempt_id, 'overlay.mp4', 'video/mp4', keys.key, 'completed',
                   3, 3, 1, 'completed', @now, @now
            FROM app.artifact ar CROSS JOIN unnest(@keys::text[]) AS keys(key)
            WHERE ar.id = @artifactId
            """, new { artifactId, keys = uploadKeys.Append(overlayKey).ToArray(), now = PlatformFactory.Start });

        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        await using (var connection = await database.DataSource.OpenConnectionAsync(cancellation))
        await using (var transaction = await connection.BeginTransactionAsync(cancellation))
        {
            var queued = await new DeleteVideoArtifactsCommand(video.Id, PlatformFactory.Start)
                .ExecuteAsync(new DbSession(connection, transaction), cancellation);
            Assert.Equal(uploadKeys.Length + 1, queued);
            await transaction.RollbackAsync(cancellation);
        }

        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));

        using var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(uploadKeys.Length + 3, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
        Assert.NotNull(await store.GetInfoAsync(overlayKey, cancellation));

        await DrainAsync(factory);
        foreach (var key in uploadKeys.Append(overlayKey).Append(video.SourceKey).Append(video.PlaybackKey))
        {
            Assert.Null(await store.GetInfoAsync(key, cancellation));
        }

        Assert.True(await Seed.QueryAsync<bool>(factory, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
    }

    [Fact]
    public async Task A_video_deletion_interrupted_by_the_object_store_finishes_on_retry_and_is_idempotent()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateAsync(new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() });
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        using var job = await ClaimRenderJobAsync(factory, video.Id, coach.Id, admin.Id);
        var uploadId = await job.UploadArtifactAsync("overlay-video", [4, 5, 6]);
        var uploadKey = await UploadKeyAsync(factory, uploadId);
        var version = Assert.Single((await ManagementSession.JsonAsync(await administrator.GetAsync("/videos"))).GetProperty("items").EnumerateArray())
            .GetProperty("version").GetInt32();
        using var direct = DirectStore(factory);

        await relay.StopAsync();
        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.NotNull(await direct.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await direct.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await direct.GetInfoAsync(uploadKey, TestContext.Current.CancellationToken));
        Assert.Equal(3, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));

        var deletions = new ObjectDeletions(factory.Services.GetRequiredService<PlatformDatabase>(), direct,
            factory.Services.GetRequiredService<PlaybackScratch>(), TimeProvider.System, NullLogger<ObjectDeletions>.Instance);
        Assert.Equal(0, await deletions.DrainAsync(TestContext.Current.CancellationToken));
        Assert.Null(await direct.GetInfoAsync(video.SourceKey, TestContext.Current.CancellationToken));
        Assert.Null(await direct.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.Null(await direct.GetInfoAsync(uploadKey, TestContext.Current.CancellationToken));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
        Assert.Equal(0, await deletions.DrainAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, (await administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: version)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staff_upload_completion_racing_video_deletion_leaves_no_object(bool completeFirst)
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        using var job = await ClaimRenderJobAsync(factory, video.Id, coach.Id, admin.Id);
        using var created = await job.SendAsync(HttpMethod.Post, "/job/artifacts/uploads",
            new { fileName = "overlay.mp4", sizeBytes = 3, contentType = "video/mp4", kind = "overlay-video" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        using var part = await job.PutPartAsync(uploadId, 1, [4, 5, 6]);
        Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        var uploadKey = await UploadKeyAsync(factory, uploadId);
        var cancellation = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        await using var connection = await database.DataSource.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        await using var gate = connection.CreateCommand();
        gate.Transaction = transaction;
        gate.CommandText = completeFirst
            ? "SELECT id FROM app.upload_session WHERE id = $1 FOR NO KEY UPDATE"
            : "SELECT id FROM app.video WHERE id = $1 FOR NO KEY UPDATE";
        gate.Parameters.Add(new Npgsql.NpgsqlParameter<Guid> { TypedValue = completeFirst ? uploadId : video.Id });
        await gate.ExecuteScalarAsync(cancellation);

        Task<HttpResponseMessage> CompleteAsync() => job.SendAsync(HttpMethod.Post, $"/job/artifacts/uploads/{uploadId}/complete");
        Task<HttpResponseMessage> DeleteAsync() => administrator.SendAsync(HttpMethod.Delete, $"/videos/{video.Id}", ifMatch: 1);
        var first = completeFirst ? CompleteAsync() : DeleteAsync();
        var firstPid = await WaitForBlockedOrCompletedAsync(factory, first, connection.ProcessID, connection.ProcessID);
        Assert.NotEqual(0, firstPid);
        var second = completeFirst ? DeleteAsync() : CompleteAsync();
        await WaitForBlockedOrCompletedAsync(factory, second, firstPid, connection.ProcessID, firstPid);
        await transaction.CommitAsync(cancellation);

        using var firstResponse = await first;
        using var secondResponse = await second;
        Assert.Equal(HttpStatusCode.NoContent, (completeFirst ? secondResponse : firstResponse).StatusCode);
        Assert.Equal(completeFirst ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (completeFirst ? firstResponse : secondResponse).StatusCode);
        await DrainAsync(factory);
        Assert.Null(await (await MediaSeed.StoreAsync(factory)).GetInfoAsync(uploadKey, cancellation));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
    }

    [Fact]
    public async Task An_artifact_deletion_returns_without_draining_the_backlog_and_the_background_sweep_finishes_it()
    {
        await using var factory = await CreateAsync();
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var administrator = await ManagementSession.SignInAsync(factory, admin);
        var store = await MediaSeed.StoreAsync(factory);
        var (_, artifactId, overlayKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.object_deletion (object_key, queued_at)
            SELECT 'backlog/' || i, @now FROM generate_series(1, 101) AS i
            """, new { now = PlatformFactory.Start });

        using var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/artifacts/{artifactId}", ifMatch: 1);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(102, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
        Assert.NotNull(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));

        await using var resumed = new PlatformFactory(factory.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        await AnalysisDriver.WaitForAsync(async () =>
            await Seed.QueryAsync<int>(resumed, "SELECT count(*)::int FROM app.object_deletion") == 0);
        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_playback_rendition_stored_after_the_video_was_deleted_is_removed(bool interruptAfterStore)
    {
        using var scratch = new ScratchFixture();
        await using var factory = await CreateAsync(scratch.Settings);
        var (coach, matchId) = await CoachAndMatchAsync(factory);
        var videoId = await MediaSeed.PendingVideoAsync(factory, matchId, coach.Id);
        using var administrator = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        var store = await MediaSeed.StoreAsync(factory);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var deletions = factory.Services.GetRequiredService<ObjectDeletions>();
        var scratchFile = scratch.PathFor($"{videoId:N}-{Guid.NewGuid():N}.mp4");
        var step = new FinishIntakeStep(
            database,
            store,
            new DeletingPreparer(factory, administrator, videoId, interruptAfterStore, scratchFile),
            deletions)
        {
            Data = new MediaIntakeData { VideoId = videoId },
        };
        var context = new StepExecutionContext { CancellationToken = TestContext.Current.CancellationToken };
        var playbackKey = MediaIntakeWorkflow.PlaybackKey(videoId);

        if (interruptAfterStore)
        {
            await Assert.ThrowsAsync<IOException>(() => step.RunAsync(context));
            Assert.NotNull(await store.GetInfoAsync(playbackKey, context.CancellationToken));
            Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));

            var resumed = factory.Services.GetRequiredService<FinishIntakeStep>();
            resumed.Data = new MediaIntakeData { VideoId = videoId };
            await resumed.RunAsync(context);
        }
        else
        {
            await step.RunAsync(context);
        }

        Assert.NotNull(await store.GetInfoAsync(playbackKey, context.CancellationToken));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
        await DrainAsync(factory);
        Assert.False(File.Exists(scratchFile));
        Assert.Null(await store.GetInfoAsync(playbackKey, context.CancellationToken));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
    }

    [Fact]
    public async Task Restart_reclaims_abandoned_playback_scratch_without_touching_other_files()
    {
        using var scratch = new ScratchFixture();
        PlatformDependencies dependencies;
        string abandoned;
        var legacy = scratch.PathFor($"{Guid.NewGuid():N}.mp4");
        var unrelated = scratch.PathFor("unrelated.mp4");
        var cancellation = TestContext.Current.CancellationToken;
        await using (var first = await CreateAsync(scratch.Settings))
        {
            dependencies = first.Dependencies;
            var (coach, matchId) = await CoachAndMatchAsync(first);
            var videoId = await MediaSeed.PendingVideoAsync(first, matchId, coach.Id);
            abandoned = scratch.PathFor($"{videoId:N}-{Guid.NewGuid():N}.mp4");
            foreach (var path in new[] { abandoned, legacy, unrelated })
            {
                await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 }, cancellation);
            }
        }

        await using var resumed = new PlatformFactory(dependencies, scratch.Settings);
        _ = resumed.Services;
        await AnalysisDriver.WaitForAsync(() => Task.FromResult(!File.Exists(abandoned) && !File.Exists(legacy)));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public async Task Analysis_and_deleted_video_intake_advance_while_the_sweeper_is_blocked()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:ObjectDeletions:SweepEnabled"] = "false" });
        using var club = await AnalysisDriver.ClubAsync(factory);
        var analysisId = await club.RequestAsync();
        var (_, detection) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(analysisId, "detection"));

        var videoId = await MediaSeed.PendingVideoAsync(factory, club.MatchId, club.CoachMember.Id);
        const string unrelatedKey = "backlog/blocked";
        var playbackKey = MediaIntakeWorkflow.PlaybackKey(videoId);
        var store = await MediaSeed.StoreAsync(factory);
        await store.PutAsync(unrelatedKey, new MemoryStream([1]), "video/mp4", cancellation);
        await store.PutAsync(playbackKey, new MemoryStream([2]), "video/mp4", cancellation);
        await Seed.ExecuteAsync(factory, """
            UPDATE app.video SET deleted_at = @now WHERE id = @videoId;
            INSERT INTO app.object_deletion (object_key, queued_at) VALUES (@unrelatedKey, @now);
            """, new { videoId, unrelatedKey, now = PlatformFactory.Start });

        await using var sweeper = new PlatformFactory(factory.Dependencies,
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        await using (var connection = await database.DataSource.OpenConnectionAsync(cancellation))
        await using (var transaction = await connection.BeginTransactionAsync(cancellation))
        {
            // Hold the first queue entry so the sweeper cannot reach the rendition queued by intake.
            await using var gate = connection.CreateCommand();
            gate.Transaction = transaction;
            gate.CommandText = "SELECT object_key FROM app.object_deletion WHERE object_key = @key FOR UPDATE";
            gate.Parameters.AddWithValue("key", unrelatedKey);
            Assert.Equal(unrelatedKey, await gate.ExecuteScalarAsync(cancellation));

            _ = sweeper.Services;
            await AnalysisDriver.WaitForAsync(() => Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @blocker = ANY(pg_blocking_pids(pid)))
                """, new { blocker = connection.ProcessID }));

            var intake = factory.Services.GetRequiredService<FinishIntakeStep>();
            intake.Data.VideoId = videoId;
            var result = await intake.RunAsync(new StepExecutionContext { CancellationToken = cancellation })
                .WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            Assert.True(result.Proceed);
            Assert.Equal(2, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.object_deletion"));
            Assert.NotNull(await store.GetInfoAsync(playbackKey, cancellation));

            await AnalysisDriver.SucceedAsync(factory, detection, "detection-results", [123, 125]);
            var (_, render) = await club.Manager.ClaimAsync(await club.WaitForJobAsync(analysisId, "render"));
            await AnalysisDriver.SucceedAsync(factory, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
            await AnalysisDriver.WaitForAsync(async () => await AnalysisDriver.WorkflowStatusAsync(factory, analysisId) == WorkflowStatus.Complete);
            Assert.Equal("completed", await club.StageAsync(analysisId));

            await transaction.CommitAsync(cancellation);
        }

        await AnalysisDriver.WaitForAsync(async () =>
        {
            sweeper.Time.Advance(ObjectDeletionSweeper.Interval);
            return await Seed.QueryAsync<int>(sweeper, "SELECT count(*)::int FROM app.object_deletion") == 0;
        });
        Assert.Null(await store.GetInfoAsync(unrelatedKey, cancellation));
        Assert.Null(await store.GetInfoAsync(playbackKey, cancellation));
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
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        var store = await MediaSeed.StoreAsync(factory);
        var (_, artifactId, overlayKey) = await CompletedAnalysisAsync(factory, store, video.Id, coach.Id, admin.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/archive")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/videos/{video.Id}/playback")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/matches/{matchId}/videos")).StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.video WHERE deleted_at IS NOT NULL"));
        Assert.NotNull(await store.GetInfoAsync(video.PlaybackKey, TestContext.Current.CancellationToken));
        Assert.NotNull(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT deleted_at IS NOT NULL FROM app.artifact WHERE id = @artifactId", new { artifactId }));
    }

    private static async Task<int> WaitForBlockedOrCompletedAsync(PlatformFactory factory, Task request, int blocker, int gate, int ignore = 0)
    {
        var waiter = 0;
        await AnalysisDriver.WaitForAsync(async () =>
        {
            waiter = await Seed.QueryAsync<int>(factory, """
                SELECT COALESCE((
                    SELECT pid FROM pg_stat_activity
                    WHERE datname = current_database() AND pid <> @ignore
                      AND pg_blocking_pids(pid) && ARRAY[@blocker, @gate]
                    LIMIT 1
                ), 0)
                """, new { blocker, gate, ignore });
            return waiter != 0 || request.IsCompleted;
        });
        return waiter;
    }

    private static async Task<StaffSession> ClaimRenderJobAsync(PlatformFactory factory, Guid videoId, Guid coachId, Guid adminId)
    {
        var manager = await StaffSeed.ManagerAsync(factory, adminId);
        var (_, jobId) = await StaffSeed.JobAsync(factory, videoId, coachId, kind: "render");
        using var staff = StaffSession.For(factory, manager.Secret);
        var (_, credential) = await staff.ClaimAsync(jobId);
        return StaffSession.For(factory, credential);
    }

    private static Task<string> UploadKeyAsync(PlatformFactory factory, Guid id) =>
        Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @id", new { id });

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

    private Task<PlatformFactory> CreateAsync(IReadOnlyDictionary<string, string?>? settings = null) => PlatformFactory.CreateAsync(
        postgres,
        objectStore,
        SmtpCaptureServer.UnreachablePort(),
        new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false", ["Herberger:ObjectDeletions:SweepEnabled"] = "false" }
            .Concat(settings ?? new Dictionary<string, string?>())
            .ToDictionary(p => p.Key, p => p.Value));

    private static async Task DrainAsync(PlatformFactory factory) =>
        Assert.Equal(0, await factory.Services.GetRequiredService<ObjectDeletions>().DrainAsync(TestContext.Current.CancellationToken));

    /// <summary>A store client that reaches the real object store even when the factory's route to it is cut.</summary>
    private ObjectStore DirectStore(PlatformFactory factory) => new(
        Options.Create(new ObjectStoreOptions
        {
            Endpoint = objectStore.Endpoint,
            Bucket = factory.Dependencies.Bucket,
            AccessKey = RustFsFixture.AccessKey,
            SecretKey = RustFsFixture.SecretKey,
        }),
        TimeProvider.System);

    /// <summary>Deletes the video during preparation and verifies the sweeper defers rendition cleanup.</summary>
    private sealed class DeletingPreparer(
        PlatformFactory factory, ManagementSession administrator, Guid videoId, bool interruptAfterStore, string scratchFile)
        : MediaPreparer(null!, factory.Services.GetRequiredService<ObjectStore>(), factory.Services.GetRequiredService<PlaybackScratch>())
    {
        public override async Task<bool> PrepareAsync(string sourceUrl, string playbackKey, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(scratchFile, new byte[] { 7, 8, 9 }, cancellationToken);
            using var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{videoId}", ifMatch: 1);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            var store = factory.Services.GetRequiredService<ObjectStore>();
            var uploadId = await store.CreateMultipartUploadAsync(playbackKey, MediaPreparer.PlaybackContentType, cancellationToken);
            Assert.Equal(1, await factory.Services.GetRequiredService<ObjectDeletions>().DrainAsync(cancellationToken));
            Assert.True(File.Exists(scratchFile));
            using var part = new MemoryStream([7, 8, 9]);
            var uploaded = await store.UploadPartAsync(playbackKey, uploadId, 1, part, part.Length, cancellationToken);
            await store.CompleteMultipartUploadAsync(playbackKey, uploadId, [uploaded], cancellationToken);
            if (interruptAfterStore)
            {
                throw new IOException("Simulated interruption after storing the rendition.");
            }

            private sealed class ScratchFixture : IDisposable
            {
                private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("herberger-scratch-test-");

                public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
                {
                    ["Herberger:Media:ScratchDirectory"] = _directory.FullName,
                };

                public string PathFor(string name) => Path.Combine(_directory.FullName, name);

                public void Dispose()
                {
                    foreach (var file in _directory.EnumerateFiles())
                    {
                        file.Delete();
                    }

                    _directory.Delete();
                }
            }

            return true;
        }
    }

    private static Task<(SeededMember Coach, Guid MatchId)> CoachAndMatchAsync(PlatformFactory factory) =>
        Media.UploadSessionTests.CoachAndMatchAsync(factory);
}
