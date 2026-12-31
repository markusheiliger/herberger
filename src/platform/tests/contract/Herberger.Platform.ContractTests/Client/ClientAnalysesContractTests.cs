using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

/// <summary>
/// Client analyses and artifact streaming against client.v1.openapi.yaml, and the denials every caller outside
/// the team gets (contracts/client-api.md § Analyses; FR-020, FR-025, FR-033).
/// </summary>
[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientAnalysesContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;
    private static readonly byte[] _detections = Encoding.UTF8.GetBytes("""{"players":[{"id":7}]}""");
    private static readonly byte[] _overlay = [0, 0, 0, 24, 102, 116, 121, 112, 105, 115, 111, 109];

    [Fact]
    public async Task Coach_requests_follows_and_streams_analyses()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        using var coach = await ClientSession.SignInAsync(factory, club.Coach);

        var requested = await coach.SendAsync(HttpMethod.Post, $"/videos/{club.VideoId}/analyses");
        await _contract.AssertMatchesAsync(requested);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var analysisId = (await ManagementSession.JsonAsync(requested)).GetProperty("analysisId").GetGuid();
        Assert.Equal($"{ClientSession.Prefix}/analyses/{analysisId}", requested.Headers.Location?.OriginalString);

        var pending = await MediaSeed.PendingVideoAsync(factory, club.MatchId, club.Coach.Id);
        var notAccepted = await coach.SendAsync(HttpMethod.Post, $"/videos/{pending}/analyses");
        await _contract.AssertMatchesAsync(notAccepted);
        Assert.Equal(HttpStatusCode.Conflict, notAccepted.StatusCode);

        var waiting = await coach.GetAsync($"/analyses/{analysisId}");
        await _contract.AssertMatchesAsync(waiting);
        var waitingAnalysis = await ManagementSession.JsonAsync(waiting);
        Assert.Equal("waiting", waitingAnalysis.GetProperty("stage").GetString());
        Assert.False(waitingAnalysis.TryGetProperty("failureReason", out _));
        Assert.Equal(PlatformFactory.Start, waitingAnalysis.GetProperty("stageChangedAt").GetDateTimeOffset());

        var (completedId, detectionsId, overlayId) = await CompletedAnalysisAsync(factory, club.VideoId, club.Coach.Id, club.Administrator.Id);
        var list = await coach.GetAsync($"/matches/{club.MatchId}/analyses");
        await _contract.AssertMatchesAsync(list);
        Assert.Equal(2, (await ManagementSession.JsonAsync(list)).GetProperty("items").GetArrayLength());

        var completed = await coach.GetAsync($"/analyses/{completedId}");
        await _contract.AssertMatchesAsync(completed);
        var body = await completed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("artifacts/", body, StringComparison.Ordinal);
        Assert.Equal(2, (await ManagementSession.JsonAsync(completed)).GetProperty("artifacts").GetArrayLength());

        var detections = await coach.GetAsync($"/artifacts/{detectionsId}");
        await _contract.AssertMatchesAsync(detections);
        Assert.Equal("application/json", detections.Content.Headers.ContentType?.MediaType);
        Assert.Equal(_detections, await detections.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        using var range = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/artifacts/{overlayId}");
        range.Headers.Range = new RangeHeaderValue(4, 7);
        var partial = await coach.Client.SendAsync(range, TestContext.Current.CancellationToken);
        await _contract.AssertMatchesAsync(partial);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("video/mp4", partial.Content.Headers.ContentType?.MediaType);
        Assert.Equal(_overlay[4..8], await partial.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        using var probe = new HttpRequestMessage(HttpMethod.Head, $"{ClientSession.Prefix}/artifacts/{overlayId}");
        probe.Headers.Range = range.Headers.Range;
        using var head = await coach.Client.SendAsync(probe, TestContext.Current.CancellationToken);
        await _contract.AssertMatchesAsync(head);
        Assert.Equal(partial.StatusCode, head.StatusCode);
        Assert.Equal(partial.Content.Headers.ContentType, head.Content.Headers.ContentType);
        Assert.Equal(partial.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
        Assert.Equal(partial.Content.Headers.ContentRange, head.Content.Headers.ContentRange);
        Assert.Equal(partial.Headers.ETag, head.Headers.ETag);
        Assert.Equal(partial.Headers.AcceptRanges, head.Headers.AcceptRanges);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        const string failureReason = "Detection did not finish. Ask your club administrator to check the Staff Manager.";
        await Seed.ExecuteAsync(factory, "UPDATE app.analysis SET stage = 'failed', failure_reason = @failureReason WHERE id = @analysisId",
            new { analysisId, failureReason });
        var failed = await coach.GetAsync($"/analyses/{analysisId}");
        await _contract.AssertMatchesAsync(failed);
        Assert.Equal(failureReason, (await ManagementSession.JsonAsync(failed)).GetProperty("failureReason").GetString());
    }

    [Fact]
    public async Task Callers_outside_the_team_are_denied_on_every_endpoint()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, detectionsId, _) = await CompletedAnalysisAsync(factory, club.VideoId, club.Coach.Id, club.Administrator.Id);
        var otherCoach = await Seed.MemberAsync(factory, "Olga Other", false);
        await MediaSeed.TeamAsync(factory, "Under 14", otherCoach.Id);
        var revoked = await Seed.MemberAsync(factory, "Rex Revoked", false);
        var teamId = await Seed.QueryAsync<Guid>(factory, "SELECT team_id FROM app.match WHERE id = @MatchId", new { club.MatchId });
        await Seed.ExecuteAsync(factory, "INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES (@teamId, @Id, now())", new { teamId, revoked.Id });

        var requests = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Post, $"/videos/{club.VideoId}/analyses"),
            (HttpMethod.Get, $"/matches/{club.MatchId}/analyses"),
            (HttpMethod.Get, $"/analyses/{analysisId}"),
            (HttpMethod.Get, $"/artifacts/{detectionsId}"),
            (HttpMethod.Head, $"/artifacts/{detectionsId}"),
        };

        using var outsiderAdministrator = await ClientSession.SignInAsync(factory, club.Administrator);
        using var outsiderCoach = await ClientSession.SignInAsync(factory, otherCoach);
        using var revokedCoach = await ClientSession.SignInAsync(factory, revoked);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE id = @Id", new { revoked.Id });
        using var anonymous = ClientSession.Anonymous(factory);

        foreach (var (caller, expected) in new[]
        {
            (outsiderAdministrator, HttpStatusCode.NotFound),
            (outsiderCoach, HttpStatusCode.NotFound),
            (revokedCoach, HttpStatusCode.Unauthorized),
            (anonymous, HttpStatusCode.Unauthorized),
        })
        {
            foreach (var (method, path) in requests)
            {
                var response = await caller.SendAsync(method, path);
                Assert.True(expected == response.StatusCode, $"{method} {path}: expected {expected}, got {response.StatusCode}.");
                if (method != HttpMethod.Head)
                {
                    await _contract.AssertMatchesAsync(response);
                }
            }
        }

        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.analysis"));
    }

    /// <summary>A completed analysis of the video with stored detection results and overlay.</summary>
    private static async Task<(Guid AnalysisId, Guid DetectionsId, Guid OverlayId)> CompletedAnalysisAsync(
        PlatformFactory factory, Guid videoId, Guid requestedBy, Guid administratorId)
    {
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, videoId, requestedBy);
        var manager = await StaffSeed.ManagerAsync(factory, administratorId);
        var attemptId = Guid.NewGuid();
        var detectionsId = Guid.NewGuid();
        var overlayId = Guid.NewGuid();
        var store = await MediaSeed.StoreAsync(factory);
        await store.PutAsync($"artifacts/{detectionsId:N}", new MemoryStream(_detections), "application/json", TestContext.Current.CancellationToken);
        await store.PutAsync($"artifacts/{overlayId:N}", new MemoryStream(_overlay), "video/mp4", TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            UPDATE app.analysis SET stage = 'completed' WHERE id = @analysisId;
            UPDATE app.job SET state = 'succeeded', attempt_count = 1 WHERE id = @jobId;
            INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
            VALUES (@attemptId, @jobId, 1, @managerId, @hash, @now, @now, 'succeeded');
            INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
            VALUES (@detectionsId, @analysisId, @attemptId, 'detection-results', @detectionsKey, 'application/json', @detectionsSize, @now),
                   (@overlayId, @analysisId, @attemptId, 'overlay-video', @overlayKey, 'video/mp4', @overlaySize, @now);
            """,
            new
            {
                analysisId,
                jobId,
                attemptId,
                managerId = manager.Id,
                hash = Guid.NewGuid().ToByteArray(),
                detectionsId,
                overlayId,
                detectionsKey = $"artifacts/{detectionsId:N}",
                overlayKey = $"artifacts/{overlayId:N}",
                detectionsSize = _detections.LongLength,
                overlaySize = _overlay.LongLength,
                now = PlatformFactory.Start,
            });
        return (analysisId, detectionsId, overlayId);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
