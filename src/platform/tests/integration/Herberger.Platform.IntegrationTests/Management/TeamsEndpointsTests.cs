using System.Net;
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
        var duplicate = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Different", creationId });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await _contract.AssertMatchesAsync(duplicate);
        Assert.Equal("Under 12", (await ManagementSession.JsonAsync(await session.GetAsync($"/teams/{id}"))).GetProperty("name").GetString());

        var renamed = await session.SendAsync(HttpMethod.Patch, $"/teams/{id}", new { name = "Under 13" }, team.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(renamed);
        var afterRename = await ManagementSession.JsonAsync(renamed);
        Assert.Equal("Under 13", afterRename.GetProperty("name").GetString());
        Assert.Equal($"\"{afterRename.GetProperty("version").GetInt32()}\"", renamed.Headers.ETag?.Tag);

        var archived = await session.SendAsync(HttpMethod.Post, $"/teams/{id}/archive", ifMatch: afterRename.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(archived);
        Assert.True((await ManagementSession.JsonAsync(archived)).GetProperty("archived").GetBoolean());
        var read = await session.GetAsync($"/teams/{id}");
        await _contract.AssertMatchesAsync(read);
        Assert.Equal(archived.Headers.ETag, read.Headers.ETag);
        Assert.True((await ManagementSession.JsonAsync(read)).GetProperty("archived").GetBoolean());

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

        var assigned = await session.SendAsync(
            HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = new[] { administrator.Id, coach.Id, invited.Id } }, team.GetProperty("version").GetInt32());

        await _contract.AssertMatchesAsync(assigned);
        var coachIds = (await ManagementSession.JsonAsync(assigned)).GetProperty("coachIds").EnumerateArray().Select(e => e.GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { administrator.Id, coach.Id, invited.Id }, coachIds);

        var revoked = await session.SendAsync(HttpMethod.Post, $"/members/{invited.Id}/revoke", ifMatch: 1);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var pagedIds = new HashSet<Guid>();
        string? cursor = null;
        do
        {
            var next = cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}";
            var page = await session.GetAsync($"/teams/{id}/coaches?limit=1{next}");
            await _contract.AssertMatchesAsync(page);
            var body = await ManagementSession.JsonAsync(page);
            pagedIds.Add(Assert.Single(body.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(new HashSet<Guid> { administrator.Id, coach.Id }, pagedIds);
    }

    [Fact]
    public async Task Oversized_coach_replacements_leave_the_roster_and_version_unchanged()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var created = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" });
        var path = $"/teams/{(await ManagementSession.JsonAsync(created)).GetProperty("id").GetGuid()}";
        var roster = await session.SendAsync(HttpMethod.Put, path + "/coaches", new { memberIds = new[] { administrator.Id } }, 1);
        var version = (await ManagementSession.JsonAsync(roster)).GetProperty("version").GetInt32();

        var tooMany = await session.SendAsync(HttpMethod.Put, path + "/coaches", new { memberIds = Enumerable.Repeat(administrator.Id, 501) }, version);
        var tooLarge = await session.SendAsync(HttpMethod.Put, path + "/coaches", new { memberIds = Array.Empty<Guid>(), padding = new string('x', 32768) }, version);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        await _contract.AssertMatchesAsync(tooMany);
        await _contract.AssertMatchesAsync(tooLarge);

        var read = await session.GetAsync(path);
        Assert.Equal(roster.Headers.ETag, read.Headers.ETag);
        Assert.Equal(administrator.Id, Assert.Single((await ManagementSession.JsonAsync(read)).GetProperty("coachIds").EnumerateArray()).GetGuid());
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
