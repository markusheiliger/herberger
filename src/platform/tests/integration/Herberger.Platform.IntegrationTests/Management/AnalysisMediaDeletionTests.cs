using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class AnalysisMediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Administrator_can_inspect_metadata_and_remove_results(bool deleteVideo)
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        var id = await club.RequestAsync();
        var detectionJob = await club.WaitForJobAsync(id, "detection");
        var (_, detection) = await club.Manager.ClaimAsync(detectionJob);
        await AnalysisDriver.SucceedAsync(factory, detection, "detection-results", "{}"u8.ToArray());
        var renderJob = await club.WaitForJobAsync(id, "render");
        var (_, render) = await club.Manager.ClaimAsync(renderJob);
        await AnalysisDriver.SucceedAsync(factory, render, "overlay-video", [0, 0, 0, 24, 102, 116, 121, 112]);
        await club.WaitForStageAsync(id, "completed");

        var listed = Assert.Single((await ReadAsync(await admin.GetAsync("/analyses?stage=completed"))).GetProperty("items").EnumerateArray());
        var detail = await ReadAsync(await admin.GetAsync($"/analyses/{id}"));
        Assert.Equal(id, listed.GetProperty("id").GetGuid());
        Assert.Equal(id, detail.GetProperty("id").GetGuid());
        Assert.Equal("completed", detail.GetProperty("stage").GetString());
        Assert.Equal(listed.GetProperty("stageChangedAt").GetDateTimeOffset(), detail.GetProperty("stageChangedAt").GetDateTimeOffset());
        var artifacts = detail.GetProperty("artifacts").EnumerateArray().ToDictionary(a => a.GetProperty("kind").GetString()!, StringComparer.Ordinal);
        Assert.Equal(2, artifacts.Count);
        var overlay = artifacts["overlay-video"];
        var results = artifacts["detection-results"];
        Assert.Equal(8, overlay.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(2, results.GetProperty("sizeBytes").GetInt64());
        Assert.All(artifacts.Values, artifact =>
            Assert.Equal(["createdAt", "id", "kind", "sizeBytes", "version"], artifact.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));

        var overlayId = overlay.GetProperty("id").GetGuid();
        var resultsId = results.GetProperty("id").GetGuid();
        var overlayPath = $"/artifacts/{overlayId}";
        var resultsPath = $"/artifacts/{resultsId}";
        var store = await MediaSeed.StoreAsync(factory);
        var overlayKey = await Seed.QueryAsync<string>(factory, "SELECT object_key FROM app.artifact WHERE id = @overlayId", new { overlayId });
        var resultsKey = await Seed.QueryAsync<string>(factory, "SELECT object_key FROM app.artifact WHERE id = @resultsId", new { resultsId });
        Assert.Equal(HttpStatusCode.OK, (await club.Coach.GetAsync(overlayPath)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await club.Coach.GetAsync(resultsPath)).StatusCode);

        var missing = await admin.SendAsync(HttpMethod.Delete, overlayPath);
        await ResponseSchemaValidator.Management.AssertMatchesAsync(missing);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);

        var deletion = deleteVideo
            ? await admin.SendAsync(HttpMethod.Delete, $"/videos/{club.VideoId}", ifMatch: 1)
            : await admin.SendAsync(HttpMethod.Delete, overlayPath, ifMatch: overlay.GetProperty("version").GetInt32());
        await ResponseSchemaValidator.Management.AssertMatchesAsync(deletion);
        Assert.Equal(HttpStatusCode.Accepted, deletion.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await club.Coach.GetAsync(overlayPath)).StatusCode);
        Assert.Equal(deleteVideo ? HttpStatusCode.NotFound : HttpStatusCode.OK, (await club.Coach.GetAsync(resultsPath)).StatusCode);
        Assert.Equal(deleteVideo ? HttpStatusCode.NotFound : HttpStatusCode.OK, (await club.Coach.GetAsync($"/analyses/{id}")).StatusCode);

        var receiptPath = Assert.IsAssignableFrom<Uri>(deletion.Headers.Location).OriginalString[ManagementSession.Prefix.Length..];
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var receipt = await ReadAsync(await admin.GetAsync(receiptPath));
            if (receipt.GetProperty("status").GetString() != "completed")
            {
                // Cleanup sweeps on the platform clock, which the tests control.
                factory.Time.Advance(TimeSpan.FromSeconds(2));
                return false;
            }

            Assert.Equal(0, receipt.GetProperty("remainingObjects").GetInt32());
            return true;
        });

        Assert.Null(await store.GetInfoAsync(overlayKey, TestContext.Current.CancellationToken));
        var remaining = await store.GetInfoAsync(resultsKey, TestContext.Current.CancellationToken);
        Assert.Equal(!deleteVideo, remaining is not null);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
            return await ManagementSession.JsonAsync(response);
        }
    }
}
