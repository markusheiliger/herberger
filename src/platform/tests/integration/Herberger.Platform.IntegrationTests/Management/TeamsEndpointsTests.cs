using System.Net;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Team administration through the Management API (data-model.md Team, Team Assignment).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class TeamsEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Team_is_created_renamed_and_archived()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);

        var creationId = Guid.NewGuid();
        var created = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12", creationId });
        await _contract.AssertMatchesAsync(created);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = await ManagementSession.JsonAsync(created);
        var id = team.GetProperty("id").GetGuid();
        Assert.Equal(creationId, id);
        Assert.Equal($"{ManagementSession.Prefix}/teams/{id}", created.Headers.Location?.OriginalString);

        var duplicate = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Duplicate", creationId });
        await _contract.AssertMatchesAsync(duplicate);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("Under 12", (await ManagementSession.JsonAsync(await session.GetAsync($"/teams/{id}"))).GetProperty("name").GetString());

        var renamed = await session.SendAsync(HttpMethod.Patch, $"/teams/{id}", new { name = "Under 13" }, team.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(renamed);
        var afterRename = await ManagementSession.JsonAsync(renamed);
        Assert.Equal("Under 13", afterRename.GetProperty("name").GetString());
        Assert.Equal($"\"{afterRename.GetProperty("version").GetInt32()}\"", renamed.Headers.ETag?.Tag);

        var archived = await session.SendAsync(HttpMethod.Post, $"/teams/{id}/archive", ifMatch: afterRename.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(archived);
        Assert.True((await ManagementSession.JsonAsync(archived)).GetProperty("archived").GetBoolean());
        var record = await session.GetAsync($"/teams/{id}");
        await _contract.AssertMatchesAsync(record);
        Assert.Equal(HttpStatusCode.OK, record.StatusCode);
        Assert.Equal(archived.Headers.ETag, record.Headers.ETag);
        Assert.True((await ManagementSession.JsonAsync(record)).GetProperty("archived").GetBoolean());

        var list = await session.GetAsync("/teams");
        await _contract.AssertMatchesAsync(list);
        Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Duplicate_active_names_are_rejected_but_archived_names_can_be_reused()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var first = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        var other = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 14" }));

        var duplicate = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "under 12" });
        var renameToDuplicate = await session.SendAsync(
            HttpMethod.Patch, $"/teams/{other.GetProperty("id").GetGuid()}", new { name = "UNDER 12" }, other.GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, renameToDuplicate.StatusCode);
        await _contract.AssertMatchesAsync(duplicate);

        await session.SendAsync(HttpMethod.Post, $"/teams/{first.GetProperty("id").GetGuid()}/archive", ifMatch: first.GetProperty("version").GetInt32());
        var reused = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" });
        Assert.Equal(HttpStatusCode.Created, reused.StatusCode);
    }

    [Fact]
    public async Task Invalid_names_are_rejected()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);

        foreach (var name in new[] { "", new string('x', 121) })
        {
            var response = await session.SendAsync(HttpMethod.Post, "/teams", new { name });
            await _contract.AssertMatchesAsync(response);
            Assert.True((await ManagementSession.JsonAsync(response)).GetProperty("errors").TryGetProperty("name", out _));
        }
    }

    [Fact]
    public async Task Any_member_who_is_not_revoked_can_coach_administrators_included()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var invited = await Seed.MemberAsync(factory, "Ivy Invited", false, MemberStatus.Invited);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var team = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        var id = team.GetProperty("id").GetGuid();
        using var client = await ClientSession.SignInAsync(factory, coach);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync("/teams"))).GetProperty("items").EnumerateArray());

        var assigned = await session.SendAsync(
            HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = new[] { administrator.Id, coach.Id, invited.Id } }, team.GetProperty("version").GetInt32());

        await _contract.AssertMatchesAsync(assigned);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal(id, Assert.Single((await ManagementSession.JsonAsync(await client.GetAsync("/teams"))).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        await session.SendAsync(HttpMethod.Post, $"/members/{invited.Id}/revoke", ifMatch: 1);
        var path = $"/teams/{id}/coaches?limit=1";
        var first = await session.GetAsync(path);
        await _contract.AssertMatchesAsync(first);
        var firstPage = await ManagementSession.JsonAsync(first);
        var cursor = firstPage.GetProperty("nextCursor").GetString();
        var second = await session.GetAsync($"{path}&cursor={cursor}");
        await _contract.AssertMatchesAsync(second);
        var secondPage = await ManagementSession.JsonAsync(second);
        Assert.Equal(JsonValueKind.Null, secondPage.GetProperty("nextCursor").ValueKind);
        var coachIds = new[] { firstPage, secondPage }.Select(page => Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(new[] { administrator.Id, coach.Id }.Order(), coachIds.Order());

        var replaced = await session.SendAsync(HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = new[] { administrator.Id } }, team.GetProperty("version").GetInt32() + 1);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await client.GetAsync("/teams"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Oversized_rosters_do_not_change_assignments_or_version()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var id = await MediaSeed.TeamAsync(factory, "Under 12", administrator.Id);
        var path = $"/teams/{id}/coaches";
        var bytes = new string(' ', 32768);
        using var request = new HttpRequestMessage(HttpMethod.Put, ManagementSession.Prefix + path)
        {
            Content = new StringContent("{\"memberIds\":[]}" + bytes, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("If-Match", "\"1\"");

        var tooMany = await session.SendAsync(HttpMethod.Put, path, new { memberIds = Enumerable.Repeat(administrator.Id, 501) }, ifMatch: 1);
        var tooLarge = await session.Client.SendAsync(request, TestContext.Current.CancellationToken);

        await _contract.AssertMatchesAsync(tooMany);
        await _contract.AssertMatchesAsync(tooLarge);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @id", new { id }));
        Assert.Equal(administrator.Id, await Seed.QueryAsync<Guid>(factory, "SELECT member_id FROM app.team_assignment WHERE team_id = @id", new { id }));
    }

    [Fact]
    public async Task Assigning_a_revoked_member_is_rejected_and_changes_nothing()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var revoked = await Seed.MemberAsync(factory, "Rex Revoked", false, MemberStatus.Revoked);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var team = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        var id = team.GetProperty("id").GetGuid();

        var response = await session.SendAsync(
            HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = new[] { administrator.Id, revoked.Id } }, team.GetProperty("version").GetInt32());

        await _contract.AssertMatchesAsync(response);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.team_assignment WHERE team_id = @id", new { id }));
    }

    [Fact]
    public async Task If_match_is_enforced()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var team = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        var id = team.GetProperty("id").GetGuid();
        var version = team.GetProperty("version").GetInt32();

        var missing = await session.SendAsync(HttpMethod.Patch, $"/teams/{id}", new { name = "Renamed" });
        var stale = await session.SendAsync(HttpMethod.Post, $"/teams/{id}/archive", ifMatch: version + 1);
        var staleCoaches = await session.SendAsync(HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = Array.Empty<Guid>() }, version + 1);
        var unknown = await session.SendAsync(HttpMethod.Patch, $"/teams/{Guid.NewGuid()}", new { name = "Renamed" }, version);

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, staleCoaches.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        foreach (var response in new[] { missing, stale, staleCoaches, unknown })
        {
            await _contract.AssertMatchesAsync(response);
        }
    }

    [Fact]
    public async Task Unsafe_requests_without_the_antiforgery_header_are_refused()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ManagementSession.Prefix}/teams")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { name = "Under 12" }),
        };
        session.Cookies.GetCookies(new Uri("https://localhost"))["XSRF-TOKEN"]!.Expired = true;

        var response = await session.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.team"));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
