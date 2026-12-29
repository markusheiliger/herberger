using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class AnalysisMediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Deleting_a_video_hides_its_analyses_and_removes_all_stored_objects()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var (analysisId, detectionId, overlayId) = await CompleteAsync(factory, club);
        var keys = (await Seed.QueryAsync<string[]>(factory,
            """
            SELECT ARRAY[v.source_key, v.playback_key] || ARRAY(
                SELECT object_key FROM app.artifact WHERE analysis_id = @analysisId)
            FROM app.video v WHERE id = @VideoId
            """, new { analysisId, club.VideoId }));
        Assert.Equal(4, keys.Length);
        var store = await MediaSeed.StoreAsync(factory);
        foreach (var key in keys)
        {
            Assert.NotNull(await store.GetInfoAsync(key, TestContext.Current.CancellationToken));
        }

        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.video WHERE id = @VideoId", new { club.VideoId });
        var deleted = await administrator.SendAsync(HttpMethod.Delete, $"/videos/{club.VideoId}", ifMatch: version);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.NotNull(deleted.Headers.Location);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/analyses/{analysisId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/artifacts/{detectionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/artifacts/{overlayId}")).StatusCode);
        var list = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/matches/{club.MatchId}/analyses"));
        Assert.Empty(list.GetProperty("items").EnumerateArray());

        await MediaDeletionTests.AssertCleanupAsync(administrator, factory, deleted.Headers.Location, keys.Length);
        foreach (var key in keys)
        {
            Assert.Null(await store.GetInfoAsync(key, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Management_shows_artifact_metadata_and_requires_a_version_to_delete()
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        var (analysisId, detectionId, overlayId) = await CompleteAsync(factory, club);
        var list = await administrator.GetAsync("/analyses?stage=completed");
        await _contract.AssertMatchesAsync(list);
        Assert.Equal(analysisId, Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var detail = await administrator.GetAsync($"/analyses/{analysisId}");
        await _contract.AssertMatchesAsync(detail);
        var body = await ManagementSession.JsonAsync(detail);
        Assert.Equal("completed", body.GetProperty("stage").GetString());
        var artifacts = body.GetProperty("artifacts").EnumerateArray().ToArray();
        var overlay = Assert.Single(artifacts, artifact => artifact.GetProperty("id").GetGuid() == overlayId);
        Assert.Equal("overlay-video", overlay.GetProperty("kind").GetString());
        Assert.Equal(3, overlay.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(new[] { "createdAt", "id", "kind", "sizeBytes", "version" },
            overlay.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        var path = $"/artifacts/{overlayId}";
        var before = await administrator.GetAsync($"{path}/deletion");
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        await _contract.AssertMatchesAsync(before);
        var version = overlay.GetProperty("version").GetInt32();
        var missing = await administrator.SendAsync(HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        var stale = await administrator.SendAsync(HttpMethod.Delete, path, ifMatch: version + 1);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(stale);
        var key = await Seed.QueryAsync<string>(factory, "SELECT object_key FROM app.artifact WHERE id = @overlayId", new { overlayId });
        var deleted = await administrator.SendAsync(HttpMethod.Delete, path, ifMatch: version);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.NotNull(deleted.Headers.Location);
        await _contract.AssertMatchesAsync(deleted);
        var receipt = await administrator.GetAsync($"{path}/deletion");
        Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);
        await _contract.AssertMatchesAsync(receipt);
        Assert.Equal((await ManagementSession.JsonAsync(deleted)).GetProperty("id").GetGuid(),
            (await ManagementSession.JsonAsync(receipt)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await club.Coach.GetAsync($"/artifacts/{detectionId}")).StatusCode);
        await MediaDeletionTests.AssertCleanupAsync(administrator, factory, deleted.Headers.Location, 1);
        var store = await MediaSeed.StoreAsync(factory);
        Assert.Null(await store.GetInfoAsync(key, TestContext.Current.CancellationToken));
    }

    private static async Task<(Guid AnalysisId, Guid DetectionId, Guid OverlayId)> CompleteAsync(PlatformFactory factory, AnalysisDriver club)
    {
        var analysisId = await club.RequestAsync();
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        var (_, credential) = await club.Manager.ClaimAsync(detection);
        await AnalysisDriver.SucceedAsync(factory, credential, "detection-results", "{}"u8.ToArray());
        var render = await club.WaitForJobAsync(analysisId, "render");
        (_, credential) = await club.Manager.ClaimAsync(render);
        await AnalysisDriver.SucceedAsync(factory, credential, "overlay-video", [1, 2, 3]);
        await club.WaitForStageAsync(analysisId, "completed");
        var ids = await Seed.QueryAsync<Guid[]>(factory,
            "SELECT ARRAY(SELECT id FROM app.artifact WHERE analysis_id = @analysisId ORDER BY kind)", new { analysisId });
        Assert.Equal(2, ids.Length);
        return (analysisId, ids[0], ids[1]);
    }
}
