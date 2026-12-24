using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Media;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.DependencyInjection;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class AnalysisMediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Deletion_during_store_loss_hides_the_video_and_retries_after_restart()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        PlatformDependencies dependencies;
        string playbackKey;
        var ct = TestContext.Current.CancellationToken;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() }))
        {
            dependencies = before.Dependencies;
            using var club = await AnalysisDriver.ClubAsync(before);
            using var admin = await ManagementSession.SignInAsync(before, club.Administrator);
            var video = await Seed.QueryAsync<(string PlaybackKey, int Version)>(before,
                "SELECT playback_key, version FROM app.video WHERE id = @VideoId", new { club.VideoId });
            playbackKey = video.PlaybackKey;
            await relay.StopAsync();
            using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{club.VideoId}", ifMatch: video.Version);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            await _contract.AssertMatchesAsync(deleted);
            Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/videos/{club.VideoId}")).StatusCode);
            Assert.Equal(1, await Seed.QueryAsync<int>(before,
                "SELECT count(*)::int FROM app.media_cleanup WHERE object_key = @playbackKey", new { playbackKey }));
        }

        await using var after = new PlatformFactory(dependencies);
        var store = await MediaSeed.StoreAsync(after);
        await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(playbackKey, ct) is null);
    }

    [Fact]
    public async Task Deleting_a_video_while_remuxing_prevents_later_playback_publication()
    {
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            configureServices: services => services.AddSingleton<MediaPreparer>(sp =>
                new PausedPreparer(sp.GetRequiredService<FfmpegSupervisor>(), prepared, resume)));
        var (coach, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var client = coach;
        var administrator = await Seed.MemberAsync(factory, "Admin", true);
        using var admin = await ManagementSession.SignInAsync(factory, administrator);
        var clip = await MediaIntakeTests.GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        using var completed = await client.UploadVideoAsync(matchId, "game.mkv", clip);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await prepared.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
            var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.video WHERE id = @videoId", new { videoId });
            using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{videoId}", ifMatch: version);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        }
        finally
        {
            resume.TrySetResult();
        }

        var workflow = await Seed.QueryAsync<string>(factory,
            """SELECT "InstanceId"::text FROM wfc."Workflow" WHERE "Reference" = @reference""",
            new { reference = videoId.ToString("N") });
        var persistence = factory.Services.GetRequiredService<IPersistenceProvider>();
        await AnalysisDriver.WaitForAsync(async () => (await persistence.GetWorkflowInstance(workflow, ct)).Status == WorkflowStatus.Complete);
        var store = await MediaSeed.StoreAsync(factory);
        Assert.Null(await store.GetInfoAsync(MediaIntakeWorkflow.PlaybackKey(videoId), ct));
    }

    [Fact]
    public async Task Deleting_a_video_removes_completed_staff_uploads_before_artifact_settlement()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        var analysisId = await club.RequestAsync();
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        var (_, credential) = await club.Manager.ClaimAsync(detection);
        using var job = StaffSession.For(factory, credential);
        var uploadId = await job.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
        var key = await Seed.QueryAsync<string>(factory, "SELECT target_key FROM app.upload_session WHERE id = @uploadId", new { uploadId });
        var store = await MediaSeed.StoreAsync(factory);
        var ct = TestContext.Current.CancellationToken;
        Assert.NotNull(await store.GetInfoAsync(key, ct));
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));

        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.video WHERE id = @VideoId", new { club.VideoId });
        using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{club.VideoId}", ifMatch: version);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(key, ct) is null);
        await club.WaitForStageAsync(analysisId, "withdrawn");
        using var outcome = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.Unauthorized, outcome.StatusCode);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deleting_analysis_media_removes_only_the_selected_objects_and_hides_them_from_coaches(bool deleteVideo)
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        var analysisId = await club.RequestAsync();
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        var (_, credential) = await club.Manager.ClaimAsync(detection);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", "{}"u8.ToArray());
        var render = await club.WaitForJobAsync(analysisId, "render");
        (_, credential) = await club.Manager.ClaimAsync(render);
        await AnalysisDriver.SucceedAsync(factory, credential, "overlay-video", [1, 2, 3]);
        await club.WaitForStageAsync(analysisId, "completed");

        var list = await admin.GetAsync("/analyses?stage=completed");
        await _contract.AssertMatchesAsync(list);
        Assert.Equal(analysisId, Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var detail = await admin.GetAsync($"/analyses/{analysisId}");
        await _contract.AssertMatchesAsync(detail);
        var artifacts = (await ManagementSession.JsonAsync(detail)).GetProperty("artifacts").EnumerateArray()
            .ToDictionary(row => row.GetProperty("kind").GetString()!, StringComparer.Ordinal);
        Assert.Equal(2, artifacts.Count);
        var overlay = artifacts["overlay-video"];
        var overlayId = overlay.GetProperty("id").GetGuid();
        var detectionId = artifacts["detection-results"].GetProperty("id").GetGuid();
        var overlayKey = await ArtifactKeyAsync(factory, overlayId);
        var detectionKey = await ArtifactKeyAsync(factory, detectionId);
        var store = await MediaSeed.StoreAsync(factory);
        var ct = TestContext.Current.CancellationToken;
        Assert.NotNull(await store.GetInfoAsync(overlayKey, ct));
        Assert.NotNull(await store.GetInfoAsync(detectionKey, ct));

        if (deleteVideo)
        {
            var videoVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.video WHERE id = @VideoId", new { club.VideoId });
            var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{club.VideoId}", ifMatch: videoVersion);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(detectionKey, ct) is null);
            Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/artifacts/{detectionId}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/analyses/{analysisId}")).StatusCode);
            Assert.Empty((await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/matches/{club.MatchId}/analyses")))
                .GetProperty("items").EnumerateArray());
        }
        else
        {
            var path = $"/artifacts/{overlayId}";
            var version = overlay.GetProperty("version").GetInt32();
            var missing = await admin.SendAsync(HttpMethod.Delete, path);
            var stale = await admin.SendAsync(HttpMethod.Delete, path, ifMatch: version + 1);
            await _contract.AssertMatchesAsync(missing);
            await _contract.AssertMatchesAsync(stale);
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.NotNull(await store.GetInfoAsync(overlayKey, ct));

            var deleted = await admin.SendAsync(HttpMethod.Delete, path, ifMatch: version);
            await _contract.AssertMatchesAsync(deleted);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            Assert.NotNull(await store.GetInfoAsync(detectionKey, ct));
            var visible = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
            Assert.Equal(detectionId, Assert.Single(visible.GetProperty("artifacts").EnumerateArray()).GetProperty("id").GetGuid());
        }

        await AnalysisDriver.WaitForAsync(async () => await store.GetInfoAsync(overlayKey, ct) is null);
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/artifacts/{overlayId}")).StatusCode);
    }

    private static Task<string> ArtifactKeyAsync(PlatformFactory factory, Guid id) =>
        Seed.QueryAsync<string>(factory, "SELECT object_key FROM app.artifact WHERE id = @id", new { id });

    private sealed class PausedPreparer(FfmpegSupervisor supervisor, TaskCompletionSource prepared, TaskCompletionSource resume)
        : MediaPreparer(supervisor)
    {
        public override async Task<FileStream?> PrepareAsync(string sourceUrl, int videoStreamIndex, CancellationToken cancellationToken)
        {
            var playback = await base.PrepareAsync(sourceUrl, videoStreamIndex, cancellationToken);
            if (playback is null)
            {
                prepared.TrySetException(new InvalidOperationException("The test clip was not remuxed."));
                return null;
            }

            prepared.TrySetResult();
            try
            {
                await resume.Task.WaitAsync(cancellationToken);
                return playback;
            }
            catch
            {
                await playback.DisposeAsync();
                throw;
            }
        }
    }
}
