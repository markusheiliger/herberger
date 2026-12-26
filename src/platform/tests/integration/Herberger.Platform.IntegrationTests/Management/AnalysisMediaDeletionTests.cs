using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class AnalysisMediaDeletionTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task An_administrator_can_delete_an_artifact_only_with_its_current_version()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var store = await MediaSeed.StoreAsync(factory);
        var (analysisId, artifactId, objectKey) = await MediaDeletionTests.CompletedAnalysisAsync(
            factory, store, club.VideoId, club.Coach.Id, club.Administrator.Id);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        using var coach = await ClientSession.SignInAsync(factory, club.Coach);
        var cancellationToken = TestContext.Current.CancellationToken;

        using var list = await administrator.GetAsync("/analyses?stage=completed");
        await _contract.AssertMatchesAsync(list);
        var item = Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(analysisId, item.GetProperty("id").GetGuid());

        using var detail = await administrator.GetAsync($"/analyses/{analysisId}");
        await _contract.AssertMatchesAsync(detail);
        var artifact = Assert.Single((await ManagementSession.JsonAsync(detail)).GetProperty("artifacts").EnumerateArray());
        Assert.Equal(artifactId, artifact.GetProperty("id").GetGuid());
        var version = artifact.GetProperty("version").GetInt32();

        var path = $"/artifacts/{artifactId}";
        using var missing = await administrator.SendAsync(HttpMethod.Delete, path);
        await _contract.AssertMatchesAsync(missing);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        using var stale = await administrator.SendAsync(HttpMethod.Delete, path, ifMatch: version + 1);
        await _contract.AssertMatchesAsync(stale);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.NotNull(await store.GetInfoAsync(objectKey, cancellationToken));

        using var deleted = await administrator.SendAsync(HttpMethod.Delete, path, ifMatch: version);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var cleanupId = (await ManagementSession.JsonAsync(deleted)).GetProperty("id").GetGuid();
        Assert.Equal($"{ManagementSession.Prefix}/media-deletions/{cleanupId}", deleted.Headers.Location?.OriginalString);
        await MediaDeletionTests.WaitForDeletionAsync(store, objectKey);
        using var hidden = await coach.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var updated = await coach.GetAsync($"/analyses/{analysisId}");
        Assert.Empty((await ManagementSession.JsonAsync(updated)).GetProperty("artifacts").EnumerateArray());
    }
}
