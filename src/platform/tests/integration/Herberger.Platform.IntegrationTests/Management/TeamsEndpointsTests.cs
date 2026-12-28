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

        var created = await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" });
        await _contract.AssertMatchesAsync(created);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = await ManagementSession.JsonAsync(created);
        var id = team.GetProperty("id").GetGuid();

        var renamed = await session.SendAsync(HttpMethod.Patch, $"/teams/{id}", new { name = "Under 13" }, team.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(renamed);
        var afterRename = await ManagementSession.JsonAsync(renamed);
        Assert.Equal("Under 13", afterRename.GetProperty("name").GetString());
        Assert.Equal($"\"{afterRename.GetProperty("version").GetInt32()}\"", renamed.Headers.ETag?.Tag);

        var archived = await session.SendAsync(HttpMethod.Post, $"/teams/{id}/archive", ifMatch: afterRename.GetProperty("version").GetInt32());
        await _contract.AssertMatchesAsync(archived);
        var afterArchive = await ManagementSession.JsonAsync(archived);
        Assert.True(afterArchive.GetProperty("archived").GetBoolean());
        var archivedVersion = afterArchive.GetProperty("version").GetInt32();

        using var renameArchived = await session.SendAsync(HttpMethod.Patch, $"/teams/{id}", new { name = "Under 14" }, archivedVersion);
        using var archiveAgain = await session.SendAsync(HttpMethod.Post, $"/teams/{id}/archive", ifMatch: archivedVersion);
        Assert.Equal(HttpStatusCode.Conflict, renameArchived.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, archiveAgain.StatusCode);

        var list = await session.GetAsync("/teams");
        await _contract.AssertMatchesAsync(list);
        var listed = Assert.Single((await ManagementSession.JsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal("Under 13", listed.GetProperty("name").GetString());
        Assert.Equal(archivedVersion, listed.GetProperty("version").GetInt32());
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
        Assert.False((await ManagementSession.JsonAsync(assigned)).TryGetProperty("coachIds", out _));
        using var roster = await session.GetAsync($"/teams/{id}/coaches");
        await _contract.AssertMatchesAsync(roster);
        var coachIds = (await ManagementSession.JsonAsync(roster)).GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("memberId").GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { administrator.Id, coach.Id, invited.Id }, coachIds);
    }

    [Fact]
    public async Task Large_rosters_are_paged_without_changing_client_access()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var coach = await Seed.MemberAsync(factory, "Late Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Large roster", coach.Id);
        await Seed.ExecuteAsync(factory,
            """
            WITH members AS (
                INSERT INTO app.member (id, email, display_name, status, security_stamp, invited_at)
                SELECT gen_random_uuid(), 'coach-' || n || '@example.org', 'Coach ' || n, 'invited', gen_random_uuid()::text, @earlier
                FROM generate_series(1, 100) AS n
                RETURNING id
            )
            INSERT INTO app.team_assignment (team_id, member_id, assigned_at)
            SELECT @teamId, id, @earlier FROM members;
            """,
            new { teamId, earlier = PlatformFactory.Start.AddDays(-1) });
        var path = $"/teams/{teamId}/coaches";

        using var first = await session.GetAsync($"{path}?limit=100");
        await _contract.AssertMatchesAsync(first);
        var firstPage = await ManagementSession.JsonAsync(first);
        Assert.Equal(100, firstPage.GetProperty("items").GetArrayLength());
        var cursor = firstPage.GetProperty("nextCursor").GetString()!;
        using var second = await session.GetAsync($"{path}?limit=100&cursor={Uri.EscapeDataString(cursor)}");
        await _contract.AssertMatchesAsync(second);
        var remaining = Assert.Single((await ManagementSession.JsonAsync(second)).GetProperty("items").EnumerateArray());
        Assert.Equal(coach.Id, remaining.GetProperty("memberId").GetGuid());

        using var client = await ClientSession.SignInAsync(factory, coach);
        using var matches = await client.GetAsync($"/teams/{teamId}/matches");
        Assert.Equal(HttpStatusCode.OK, matches.StatusCode);
    }

    [Fact]
    public async Task Revocation_and_reinvitation_invalidate_paged_rosters_and_conditional_replacements()
    {
        await using var factory = await CreateAsync();
        var admin = await Seed.MemberAsync(factory, "Administrator", true);
        var coach = await Seed.MemberAsync(factory, "Coach", false);
        using var session = await ManagementSession.SignInAsync(factory, admin);
        var teamId = await MediaSeed.TeamAsync(factory, "Eligibility roster", admin.Id);
        var teamPath = $"/teams/{teamId}";
        var rosterPath = $"{teamPath}/coaches";
        var memberPath = $"/members/{coach.Id}";
        var team = await ManagementSession.JsonAsync(await session.GetAsync(teamPath));
        using var assigned = await session.SendAsync(HttpMethod.Put, rosterPath, new { memberIds = new[] { admin.Id, coach.Id } }, team.GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var assignmentVersion = (await ManagementSession.JsonAsync(assigned)).GetProperty("version").GetInt32();
        await Seed.ExecuteAsync(factory, "UPDATE app.team_assignment SET assigned_at = @earlier WHERE team_id = @teamId AND member_id = @adminId",
            new { earlier = PlatformFactory.Start.AddDays(-1), teamId, adminId = admin.Id });

        using var first = await session.GetAsync($"{rosterPath}?limit=1");
        var firstPage = await ManagementSession.JsonAsync(first);
        var cursor = Uri.EscapeDataString(firstPage.GetProperty("nextCursor").GetString()!);
        var member = await ManagementSession.JsonAsync(await session.GetAsync(memberPath));
        using var revoked = await session.SendAsync(HttpMethod.Post, $"{memberPath}/revoke", ifMatch: member.GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        using var second = await session.GetAsync($"{rosterPath}?limit=1&cursor={cursor}");
        await _contract.AssertMatchesAsync(second);
        Assert.Empty((await ManagementSession.JsonAsync(second)).GetProperty("items").EnumerateArray());
        using var afterRevoke = await session.GetAsync(teamPath);
        var revokedTeam = await ManagementSession.JsonAsync(afterRevoke);
        Assert.Equal(assignmentVersion + 1, revokedTeam.GetProperty("version").GetInt32());
        Assert.Equal(assignmentVersion, revokedTeam.GetProperty("coachAssignmentVersion").GetInt32());
        using var staleAfterRevoke = await session.SendAsync(HttpMethod.Put, rosterPath, new { memberIds = new[] { admin.Id } }, assignmentVersion);
        Assert.Equal(HttpStatusCode.Conflict, staleAfterRevoke.StatusCode);
        await _contract.AssertMatchesAsync(staleAfterRevoke);

        using var reinvited = await session.SendAsync(HttpMethod.Post, $"{memberPath}/reinvite",
            ifMatch: (await ManagementSession.JsonAsync(revoked)).GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.OK, reinvited.StatusCode);
        using var staleAfterReinvite = await session.SendAsync(HttpMethod.Put, rosterPath, new { memberIds = new[] { admin.Id } }, assignmentVersion + 1);
        Assert.Equal(HttpStatusCode.Conflict, staleAfterReinvite.StatusCode);
        await _contract.AssertMatchesAsync(staleAfterReinvite);
        using var afterReinvite = await session.GetAsync(teamPath);
        var reinvitedTeam = await ManagementSession.JsonAsync(afterReinvite);
        Assert.Equal(assignmentVersion + 2, reinvitedTeam.GetProperty("version").GetInt32());
        Assert.Equal(assignmentVersion, reinvitedTeam.GetProperty("coachAssignmentVersion").GetInt32());
        using var roster = await session.GetAsync(rosterPath);
        Assert.Contains((await ManagementSession.JsonAsync(roster)).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("memberId").GetGuid() == coach.Id);
    }

    [Fact]
    public async Task Roster_replacement_rejects_oversized_requests_without_mutation_and_supports_500_coaches()
    {
        await using var factory = await CreateAsync();
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, admin);
        var id = await MediaSeed.TeamAsync(factory, "Bounded roster", admin.Id);
        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @id", new { id });
        var memberIds = await Seed.QueryAsync<Guid[]>(factory,
            """
            WITH members AS (
                INSERT INTO app.member (id, email, display_name, status, security_stamp, invited_at)
                SELECT gen_random_uuid(), 'roster-' || n || '@example.org', 'Coach ' || n, 'invited', gen_random_uuid()::text, @now
                FROM generate_series(1, 500) AS n
                RETURNING id
            )
            SELECT array_agg(id) FROM members;
            """, new { now = PlatformFactory.Start });
        var path = $"/teams/{id}/coaches";
        const string rosterSql = "SELECT array_agg(member_id ORDER BY member_id) FROM app.team_assignment WHERE team_id = @id";

        using var tooMany = await session.SendAsync(HttpMethod.Put, path, new { memberIds = memberIds.Append(memberIds[0]).ToArray() }, version);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        await _contract.AssertMatchesAsync(tooMany);
        Assert.True((await ManagementSession.JsonAsync(tooMany)).GetProperty("errors").TryGetProperty("memberIds", out _));

        using var tooLarge = await session.SendAsync(HttpMethod.Put, path, new { memberIds, padding = new string('x', 32 * 1024) }, version);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        await _contract.AssertMatchesAsync(tooLarge);

        Assert.Equal(version, await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @id", new { id }));
        Assert.Equal(admin.Id, Assert.Single(await Seed.QueryAsync<Guid[]>(factory, rosterSql, new { id })));

        using var replaced = await session.SendAsync(HttpMethod.Put, path, new { memberIds }, version);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        await _contract.AssertMatchesAsync(replaced);
        Assert.Equal(version + 1, (await ManagementSession.JsonAsync(replaced)).GetProperty("version").GetInt32());
        Assert.Equal(memberIds.Order(), (await Seed.QueryAsync<Guid[]>(factory, rosterSql, new { id })).Order());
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

        using var eligible = await session.GetAsync("/members?eligibleForCoaching=true");
        await _contract.AssertMatchesAsync(eligible);
        var member = Assert.Single((await ManagementSession.JsonAsync(eligible)).GetProperty("items").EnumerateArray());
        Assert.Equal(administrator.Id, member.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Coach_sees_assignment_and_removal_on_the_next_request()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = await ClientSession.SignInAsync(factory, coach);
        var team = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        var id = team.GetProperty("id").GetGuid();
        var matches = $"/teams/{id}/matches";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(matches)).StatusCode);

        var assigned = await session.SendAsync(HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = new[] { coach.Id } }, team.GetProperty("version").GetInt32());
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await _contract.AssertMatchesAsync(assigned);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(matches)).StatusCode);

        var version = (await ManagementSession.JsonAsync(assigned)).GetProperty("version").GetInt32();
        var removed = await session.SendAsync(HttpMethod.Put, $"/teams/{id}/coaches", new { memberIds = Array.Empty<Guid>() }, version);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(matches)).StatusCode);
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

    [Theory]
    [InlineData(null)]
    [InlineData("invalid-request-token")]
    public async Task Unsafe_requests_without_a_valid_antiforgery_header_are_refused_and_audited(string? token)
    {
        await using var factory = await CreateAsync();
        var admin = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, admin);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ManagementSession.Prefix}/teams")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { name = "Under 12" }),
        };
        session.Cookies.GetCookies(new Uri("https://localhost"))["XSRF-TOKEN"]!.Expired = true;
        if (token is not null)
        {
            request.Headers.Add("X-XSRF-TOKEN", token);
        }

        using var response = await session.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        Assert.Equal("The request could not be verified. Reload the page and try again.",
            (await ManagementSession.JsonAsync(response)).GetProperty("detail").GetString());
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.team"));
        var denial = await Seed.QueryAsync<(string CallerKind, Guid CallerId, string Operation, string Reason)>(factory,
            "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial");
        Assert.Equal(("member", admin.Id, "POST /api/management/v1/teams", "forbidden"), denial);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
