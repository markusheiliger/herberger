using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ManagementAnalysesContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Administrator_lists_and_reads_club_analyses_and_deletes_an_artifact_using_its_version()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, detectionsId, overlayId) = await StaffSeed.CompletedAnalysisAsync(
            factory, club.VideoId, club.Coach.Id, club.Administrator.Id, "{}"u8.ToArray(), [1, 2, 3]);
        await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);

        using var list = await admin.GetAsync("/analyses?stage=completed");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await _contract.AssertMatchesAsync(list);
        var page = await ManagementSession.JsonAsync(list);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        var listed = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(analysisId, listed.GetProperty("id").GetGuid());
        Assert.Equal("completed", listed.GetProperty("stage").GetString());

        var detailPath = $"/analyses/{analysisId}";
        using var detail = await admin.GetAsync(detailPath);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        await _contract.AssertMatchesAsync(detail);
        var analysis = await ManagementSession.JsonAsync(detail);
        Assert.Equal(analysisId, analysis.GetProperty("id").GetGuid());
        Assert.Equal(club.VideoId, analysis.GetProperty("videoId").GetGuid());
        Assert.Equal(club.MatchId, analysis.GetProperty("matchId").GetGuid());
        Assert.Equal(club.Coach.DisplayName, analysis.GetProperty("requestedByName").GetString());
        Assert.DoesNotContain("artifacts/", analysis.GetRawText(), StringComparison.Ordinal);
        var artifacts = analysis.GetProperty("artifacts");
        Assert.Equal(2, artifacts.GetArrayLength());
        var detections = Assert.Single(artifacts.EnumerateArray(), a => a.GetProperty("id").GetGuid() == detectionsId);
        Assert.Equal("detection-results", detections.GetProperty("kind").GetString());
        var version = detections.GetProperty("version").GetInt32();

        var artifactPath = $"/artifacts/{detectionsId}";
        using var missingVersion = await admin.SendAsync(HttpMethod.Delete, artifactPath);
        await AssertProblemAsync(missingVersion, HttpStatusCode.PreconditionRequired, "precondition-required");
        using var staleVersion = await admin.SendAsync(HttpMethod.Delete, artifactPath, ifMatch: version + 1);
        await AssertProblemAsync(staleVersion, HttpStatusCode.Conflict, "conflict");
        using var deleted = await admin.SendAsync(HttpMethod.Delete, artifactPath, ifMatch: version);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await _contract.AssertMatchesAsync(deleted);
        Assert.Empty(await deleted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Null(deleted.Content.Headers.ContentType);

        using var deletedAgain = await admin.SendAsync(HttpMethod.Delete, artifactPath, ifMatch: version);
        await AssertProblemAsync(deletedAgain, HttpStatusCode.NotFound, "not-found");
        using var updated = await admin.GetAsync(detailPath);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await _contract.AssertMatchesAsync(updated);
        var remaining = Assert.Single((await ManagementSession.JsonAsync(updated)).GetProperty("artifacts").EnumerateArray());
        Assert.Equal(overlayId, remaining.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Management_analysis_and_artifact_operations_return_documented_problems()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        using var coach = await ManagementSession.SignInAsync(factory, club.Coach);
        using var anonymous = ManagementSession.Anonymous(factory);
        var missingAnalysis = $"/analyses/{Guid.NewGuid()}";
        using var invalidStage = await admin.GetAsync("/analyses?stage=unknown");
        await AssertProblemAsync(invalidStage, HttpStatusCode.BadRequest, "validation-failed");
        using var missing = await admin.GetAsync(missingAnalysis);
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "not-found");

        var requests = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/analyses"),
            (HttpMethod.Get, missingAnalysis),
            (HttpMethod.Delete, $"/artifacts/{Guid.NewGuid()}"),
        };
        foreach (var (method, path) in requests)
        {
            using var unauthorized = await anonymous.SendAsync(method, path);
            await AssertProblemAsync(unauthorized, HttpStatusCode.Unauthorized, "unauthenticated");
            using var forbidden = await coach.SendAsync(method, path);
            await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string slug)
    {
        Assert.Equal(status, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        Assert.Equal($"https://herberger.app/problems/{slug}", await ManagementSession.ProblemTypeAsync(response));
    }
}
