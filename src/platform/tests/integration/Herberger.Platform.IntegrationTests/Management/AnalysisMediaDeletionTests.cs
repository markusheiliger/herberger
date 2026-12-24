using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class AnalysisMediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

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
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Null(await store.GetInfoAsync(detectionKey, ct));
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
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.NotNull(await store.GetInfoAsync(detectionKey, ct));
            var visible = await ManagementSession.JsonAsync(await club.Coach.GetAsync($"/analyses/{analysisId}"));
            Assert.Equal(detectionId, Assert.Single(visible.GetProperty("artifacts").EnumerateArray()).GetProperty("id").GetGuid());
        }

        Assert.Null(await store.GetInfoAsync(overlayKey, ct));
        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync($"/artifacts/{overlayId}")).StatusCode);
    }

    private static Task<string> ArtifactKeyAsync(PlatformFactory factory, Guid id) =>
        Seed.QueryAsync<string>(factory, "SELECT object_key FROM app.artifact WHERE id = @id", new { id });
}
