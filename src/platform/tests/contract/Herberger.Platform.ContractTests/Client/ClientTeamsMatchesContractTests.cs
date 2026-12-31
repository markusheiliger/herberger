using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

/// <summary>
/// Client teams and matches against client.v1.openapi.yaml, and the denials every caller outside the team gets
/// (contracts/client-api.md; FR-041, FR-042, SC-003).
/// </summary>
[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientTeamsMatchesContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Coach_lists_teams_and_manages_matches()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        await MediaSeed.TeamAsync(factory, "Under 14");
        using var client = await ClientSession.SignInAsync(factory, coach);

        var teams = await client.GetAsync("/teams");
        await _contract.AssertMatchesAsync(teams);
        Assert.Equal([teamId], (await ManagementSession.JsonAsync(teams)).GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));

        var created = await client.SendAsync(HttpMethod.Post, $"/teams/{teamId}/matches", new { title = "Home game", notes = "Bring <b>balls</b>" });
        await _contract.AssertMatchesAsync(created);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var match = await ManagementSession.JsonAsync(created);
        var matchId = match.GetProperty("id").GetGuid();
        var version = match.GetProperty("version").GetInt32();
        Assert.Equal("Bring <b>balls</b>", match.GetProperty("notes").GetString());

        var read = await client.GetAsync($"/matches/{matchId}");
        await _contract.AssertMatchesAsync(read);
        Assert.Equal($"\"{version}\"", read.Headers.ETag?.Tag);

        var missingIfMatch = await client.SendAsync(HttpMethod.Patch, $"/matches/{matchId}", new { title = "Away game" });
        var stale = await client.SendAsync(HttpMethod.Patch, $"/matches/{matchId}", new { title = "Away game" }, version + 1);
        var invalid = await client.SendAsync(HttpMethod.Patch, $"/matches/{matchId}", new { title = "" }, version);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingIfMatch.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        foreach (var response in new[] { missingIfMatch, stale, invalid })
        {
            await _contract.AssertMatchesAsync(response);
        }

        var updated = await client.SendAsync(HttpMethod.Patch, $"/matches/{matchId}", new { title = "Away game" }, version);
        await _contract.AssertMatchesAsync(updated);
        Assert.Equal("Away game", (await ManagementSession.JsonAsync(updated)).GetProperty("title").GetString());

        var list = await client.GetAsync($"/teams/{teamId}/matches");
        await _contract.AssertMatchesAsync(list);
        Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());

        var archivePath = $"/matches/{matchId}/archive";
        var missingArchiveVersion = await client.SendAsync(HttpMethod.Post, archivePath);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingArchiveVersion.StatusCode);
        await _contract.AssertMatchesAsync(missingArchiveVersion);
        var staleArchiveVersion = await client.SendAsync(HttpMethod.Post, archivePath, ifMatch: version);
        Assert.Equal(HttpStatusCode.Conflict, staleArchiveVersion.StatusCode);
        await _contract.AssertMatchesAsync(staleArchiveVersion);

        var archived = await client.SendAsync(HttpMethod.Post, archivePath, ifMatch: version + 1);
        await _contract.AssertMatchesAsync(archived);
        Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
        var repeated = await client.SendAsync(HttpMethod.Post, archivePath);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        await _contract.AssertMatchesAsync(repeated);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync($"/teams/{teamId}/matches"))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/matches/{matchId}")).StatusCode);
    }

    [Fact]
    public async Task Match_pages_are_bounded_and_non_json_mutations_are_rejected()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        await Seed.ExecuteAsync(factory,
            """
            INSERT INTO app.match (id, team_id, title, created_by, created_at)
            SELECT gen_random_uuid(), @teamId, 'Game ' || n, @coachId, @now FROM generate_series(1, 101) AS n
            """,
            new { teamId, coachId = coach.Id, now = PlatformFactory.Start });
        using var client = await ClientSession.SignInAsync(factory, coach);

        var path = $"/teams/{teamId}/matches";
        var first = await client.GetAsync($"{path}?limit=100");
        await _contract.AssertMatchesAsync(first);
        var page = await ManagementSession.JsonAsync(first);
        Assert.Equal(100, page.GetProperty("items").GetArrayLength());
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        var second = await client.GetAsync($"{path}?limit=100&cursor={cursor}");
        await _contract.AssertMatchesAsync(second);
        var next = await ManagementSession.JsonAsync(second);
        var last = Assert.Single(next.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.DoesNotContain(page.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == last);

        using var response = await client.Client.PostAsync(ClientSession.Prefix + path, new StringContent("not JSON"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
    }

    [Fact]
    public async Task An_administrator_reaches_exactly_the_teams_they_are_assigned_to()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var assigned = await MediaSeed.TeamAsync(factory, "Under 12", administrator.Id);
        var other = await MediaSeed.TeamAsync(factory, "Under 14");
        using var client = await ClientSession.SignInAsync(factory, administrator);

        var teams = await ManagementSession.JsonAsync(await client.GetAsync("/teams"));

        Assert.Equal([assigned], teams.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/teams/{assigned}/matches")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/teams/{other}/matches")).StatusCode);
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

        var requests = new (HttpMethod Method, string Path, object? Body, bool NeedsIfMatch)[]
        {
            (HttpMethod.Get, $"/teams/{teamId}/matches", null, false),
            (HttpMethod.Post, $"/teams/{teamId}/matches", new { title = "Intruder game" }, false),
            (HttpMethod.Get, $"/matches/{matchId}", null, false),
            (HttpMethod.Patch, $"/matches/{matchId}", new { title = "Renamed" }, true),
            (HttpMethod.Post, $"/matches/{matchId}/archive", null, false),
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
            foreach (var (method, path, body, needsIfMatch) in requests)
            {
                var response = await caller.SendAsync(method, path, body, needsIfMatch ? 1 : null);
                Assert.True(expected == response.StatusCode, $"{method} {path}: expected {expected}, got {response.StatusCode}.");
                await _contract.AssertMatchesAsync(response);
            }
        }

        Assert.DoesNotContain(
            teamId,
            (await ManagementSession.JsonAsync(await outsiderCoach.GetAsync("/teams"))).GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.match WHERE archived_at IS NULL"));
        Assert.Equal("Home game", await Seed.QueryAsync<string>(factory, "SELECT title FROM app.match WHERE id = @matchId", new { matchId }));
        Assert.True(await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.access_denial") >= requests.Length * 4);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
