using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

/// <summary>
/// Client video uploads, details and playback against client.v1.openapi.yaml, and the denials every caller
/// outside the team gets (contracts/client-api.md § Videos; FR-041, FR-042, SC-003).
/// </summary>
[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientVideosContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Coach_uploads_lists_and_plays_videos()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, coach.Id);
        var store = await MediaSeed.StoreAsync(factory);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var content = new byte[4096];
        Random.Shared.NextBytes(content);

        var created = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = content.LongLength, contentType = "video/x-matroska" });
        await _contract.AssertMatchesAsync(created);
        var upload = await ManagementSession.JsonAsync(created);
        var uploadId = upload.GetProperty("uploadId").GetGuid();
        Assert.Equal(1, upload.GetProperty("partCount").GetInt32());

        var tooLarge = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "huge.mkv", sizeBytes = 21L * 1024 * 1024 * 1024, contentType = "video/x-matroska" });
        await _contract.AssertMatchesAsync(tooLarge);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        var part = await client.PutPartAsync(matchId, uploadId, 1, content);
        await _contract.AssertMatchesAsync(part);
        var progress = await client.GetAsync($"/matches/{matchId}/videos/uploads/{uploadId}");
        await _contract.AssertMatchesAsync(progress);
        Assert.Equal([1], (await ManagementSession.JsonAsync(progress)).GetProperty("receivedParts").EnumerateArray().Select(p => p.GetInt32()));

        var completed = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
        await _contract.AssertMatchesAsync(completed);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();

        var list = await client.GetAsync($"/matches/{matchId}/videos");
        await _contract.AssertMatchesAsync(list);
        var detail = await client.GetAsync($"/videos/{videoId}");
        await _contract.AssertMatchesAsync(detail);
        var body = await detail.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("media/", body, StringComparison.Ordinal);

        var notPlayable = await client.GetAsync($"/videos/{videoId}/playback");
        await _contract.AssertMatchesAsync(notPlayable);
        Assert.Equal(HttpStatusCode.Conflict, notPlayable.StatusCode);

        var accepted = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, content);
        var playback = await client.GetAsync($"/videos/{accepted.Id}/playback");
        await _contract.AssertMatchesAsync(playback);
        Assert.Equal(content, await playback.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var playbackPath = $"{ClientSession.Prefix}/videos/{accepted.Id}/playback";
        await MediaHeadContract.AssertReadableAsync(_contract, client.Client, playbackPath, content.LongLength);
        await store.DeleteAsync(accepted.PlaybackKey, TestContext.Current.CancellationToken);
        await MediaHeadContract.AssertUnavailableAsync(_contract, client.Client, playbackPath);

        var cancelled = await client.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "other.mkv", sizeBytes = 10L, contentType = "video/x-matroska" });
        var cancelledId = (await ManagementSession.JsonAsync(cancelled)).GetProperty("uploadId").GetGuid();
        var cancel = await client.SendAsync(HttpMethod.Delete, $"/matches/{matchId}/videos/uploads/{cancelledId}");
        await _contract.AssertMatchesAsync(cancel);
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
    }

    [Fact]
    public async Task Callers_outside_the_team_are_denied_on_every_endpoint()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var revoked = await Seed.MemberAsync(factory, "Rex Revoked", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id, revoked.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, coach.Id);
        var otherCoach = await Seed.MemberAsync(factory, "Olga Other", false);
        await MediaSeed.TeamAsync(factory, "Under 14", otherCoach.Id);
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [1, 2, 3]);
        using var owner = await ClientSession.SignInAsync(factory, coach);
        var created = await owner.SendAsync(
            HttpMethod.Post, $"/matches/{matchId}/videos/uploads", new { fileName = "game.mkv", sizeBytes = 3L, contentType = "video/x-matroska" });
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        var uploads = $"/matches/{matchId}/videos/uploads";

        var requests = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, uploads, new { fileName = "intruder.mkv", sizeBytes = 3L, contentType = "video/x-matroska" }),
            (HttpMethod.Get, $"{uploads}/{uploadId}", null),
            (HttpMethod.Put, $"{uploads}/{uploadId}/parts/1", null),
            (HttpMethod.Post, $"{uploads}/{uploadId}/complete", null),
            (HttpMethod.Delete, $"{uploads}/{uploadId}", null),
            (HttpMethod.Get, $"/matches/{matchId}/videos", null),
            (HttpMethod.Get, $"/videos/{video.Id}", null),
            (HttpMethod.Get, $"/videos/{video.Id}/playback", null),
            (HttpMethod.Head, $"/videos/{video.Id}/playback", null),
        };

        using var outsiderAdministrator = await ClientSession.SignInAsync(factory, administrator);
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
            foreach (var (method, path, body) in requests)
            {
                var response = method == HttpMethod.Put
                    ? await caller.PutPartAsync(matchId, uploadId, 1, [1, 2, 3])
                    : await caller.SendAsync(method, path, body);
                Assert.True(expected == response.StatusCode, $"{method} {path}: expected {expected}, got {response.StatusCode}.");
                await _contract.AssertMatchesAsync(response);
                if (method != HttpMethod.Head)
                {
                    var problem = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                    Assert.DoesNotContain(video.Id.ToString(), problem, StringComparison.Ordinal);
                    Assert.DoesNotContain(uploadId.ToString(), problem, StringComparison.Ordinal);
                    Assert.DoesNotContain(video.PlaybackKey, problem, StringComparison.Ordinal);
                }
            }
        }

        // A teammate who didn't start the upload can't touch it either.
        var teammate = await Seed.MemberAsync(factory, "Tia Teammate", false);
        await Seed.ExecuteAsync(factory, "INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES (@teamId, @Id, now())", new { teamId, teammate.Id });
        using var teammateClient = await ClientSession.SignInAsync(factory, teammate);
        Assert.Equal(HttpStatusCode.NotFound, (await teammateClient.GetAsync($"{uploads}/{uploadId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await teammateClient.GetAsync($"/videos/{video.Id}")).StatusCode);

        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.upload_session"));
        Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
        Assert.Equal((requests.Length * 4) + 1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.access_denial"));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
