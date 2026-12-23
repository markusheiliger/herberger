using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using static Herberger.Platform.ContractTests.Management.ManagementResponse;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ManagementAdministrationContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Member_responses_carry_current_versions_through_invitation_and_access_changes()
    {
        await using var factory = await CreateAsync();
        using var admin = await SignInAsync(factory);
        var invitation = new { email = "contract.coach@example.org", displayName = "Contract Coach", isAdministrator = false };

        using var invalid = await admin.SendAsync(HttpMethod.Post, "/members/invitations", new { email = "", displayName = "" });
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var invited = await admin.SendAsync(HttpMethod.Post, "/members/invitations", invitation);
        var member = await AssertVersionedAsync(invited, HttpStatusCode.Created);
        var id = member.GetProperty("id").GetGuid();
        Assert.Equal(invitation.email, member.GetProperty("email").GetString());
        Assert.Equal("invited", member.GetProperty("status").GetString());

        using var duplicate = await admin.SendAsync(HttpMethod.Post, "/members/invitations", invitation);
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "conflict");
        using var list = await admin.GetAsync("/members");
        var listed = Assert.Single((await AssertJsonAsync(list)).GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);
        Assert.Equal(Version(member), Version(listed));

        var path = $"/members/{id}";
        using var updated = await admin.SendAsync(HttpMethod.Patch, path, new { isAdministrator = true }, Version(listed));
        var promoted = await AssertVersionedAsync(updated);
        Assert.True(promoted.GetProperty("isAdministrator").GetBoolean());
        using var stale = await admin.SendAsync(HttpMethod.Post, $"{path}/revoke", ifMatch: Version(listed));
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "conflict");
        using var refreshed = await admin.GetAsync(path);
        var current = await AssertVersionedAsync(refreshed);
        Assert.True(current.GetProperty("isAdministrator").GetBoolean());
        Assert.Equal(Version(promoted), Version(current));
        using var revoked = await admin.SendAsync(HttpMethod.Post, $"{path}/revoke", ifMatch: Version(current));
        var revokedMember = await AssertVersionedAsync(revoked);
        Assert.Equal("revoked", revokedMember.GetProperty("status").GetString());
        using var reinvited = await admin.SendAsync(HttpMethod.Post, $"{path}/reinvite", ifMatch: Version(revokedMember));
        var reinvitedMember = await AssertVersionedAsync(reinvited);
        Assert.Equal(id, reinvitedMember.GetProperty("id").GetGuid());
        Assert.Equal("invited", reinvitedMember.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Team_responses_carry_current_versions_through_rename_assignment_and_archive()
    {
        await using var factory = await CreateAsync();
        using var admin = await SignInAsync(factory);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);

        using var invalid = await admin.SendAsync(HttpMethod.Post, "/teams", new { name = "" });
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var created = await admin.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" });
        var team = await AssertVersionedAsync(created, HttpStatusCode.Created);
        var id = team.GetProperty("id").GetGuid();
        var path = $"/teams/{id}";

        using var renamed = await admin.SendAsync(HttpMethod.Patch, path, new { name = "Under 13" }, Version(team));
        var renamedTeam = await AssertVersionedAsync(renamed);
        Assert.Equal("Under 13", renamedTeam.GetProperty("name").GetString());
        var roster = new { memberIds = new[] { coach.Id } };
        using var stale = await admin.SendAsync(HttpMethod.Put, $"{path}/coaches", roster, Version(team));
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "conflict");
        Assert.True((await AssertJsonAsync(stale, HttpStatusCode.Conflict)).GetProperty("staleVersion").GetBoolean());
        using var refreshed = await admin.GetAsync(path);
        var current = await AssertVersionedAsync(refreshed);
        Assert.Equal("Under 13", current.GetProperty("name").GetString());
        Assert.Equal(Version(renamedTeam), Version(current));
        using var assigned = await admin.SendAsync(HttpMethod.Put, $"{path}/coaches", roster, Version(current));
        var assignedTeam = await AssertVersionedAsync(assigned);
        Assert.False(assignedTeam.TryGetProperty("coachIds", out _));
        using var assignedCoaches = await admin.GetAsync($"{path}/coaches");
        var assignment = Assert.Single((await AssertJsonAsync(assignedCoaches)).GetProperty("items").EnumerateArray());
        Assert.Equal(coach.Id, assignment.GetProperty("id").GetGuid());
        using var archived = await admin.SendAsync(HttpMethod.Post, $"{path}/archive", ifMatch: Version(assignedTeam));
        var archivedTeam = await AssertVersionedAsync(archived);
        Assert.True(archivedTeam.GetProperty("archived").GetBoolean());

        using var list = await admin.GetAsync("/teams");
        var listed = Assert.Single((await AssertJsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(id, listed.GetProperty("id").GetGuid());
        Assert.Equal(Version(archivedTeam), Version(listed));
    }

    [Fact]
    public async Task Large_team_rosters_are_returned_only_in_bounded_pages()
    {
        await using var factory = await CreateAsync();
        using var admin = await SignInAsync(factory);
        using var created = await admin.SendAsync(HttpMethod.Post, "/teams", new { name = "Large Team" });
        var team = await AssertVersionedAsync(created, HttpStatusCode.Created);
        var path = $"/teams/{team.GetProperty("id").GetGuid()}";
        var memberIds = Enumerable.Range(1, 101).Select(_ => Guid.NewGuid()).ToArray();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.member (id, email, display_name, status, security_stamp, invited_at)
            SELECT id, id::text || '@example.org', 'Coach ' || position, 'invited', id::text, @now
            FROM unnest(@memberIds::uuid[]) WITH ORDINALITY AS members(id, position)
            """, new { memberIds, now = factory.Time.GetUtcNow() });

        using var assigned = await admin.SendAsync(HttpMethod.Put, $"{path}/coaches", new { memberIds }, Version(team));
        var updated = await AssertVersionedAsync(assigned);
        Assert.False(updated.TryGetProperty("coachIds", out _));
        using var renamed = await admin.SendAsync(HttpMethod.Patch, path, new { name = "Large Roster" }, Version(updated));
        Assert.False((await AssertVersionedAsync(renamed)).TryGetProperty("coachIds", out _));
        using var list = await admin.GetAsync("/teams");
        Assert.False(Assert.Single((await AssertJsonAsync(list)).GetProperty("items").EnumerateArray()).TryGetProperty("coachIds", out _));

        using var firstResponse = await admin.GetAsync($"{path}/coaches?limit=999");
        var first = await AssertJsonAsync(firstResponse);
        Assert.Equal(100, first.GetProperty("items").GetArrayLength());
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        using var lastResponse = await admin.GetAsync($"{path}/coaches?cursor={Uri.EscapeDataString(cursor)}");
        var last = await AssertJsonAsync(lastResponse);
        Assert.Single(last.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, last.GetProperty("nextCursor").ValueKind);
        var returnedIds = first.GetProperty("items").EnumerateArray().Concat(last.GetProperty("items").EnumerateArray())
            .Select(item => item.GetProperty("id").GetGuid());
        Assert.Equal(memberIds.Order(), returnedIds.Order());

        using var invalid = await admin.GetAsync($"{path}/coaches?cursor=invalid");
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var missing = await admin.GetAsync($"/teams/{Guid.NewGuid()}/coaches");
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Email_delivery_responses_document_the_failed_page_and_empty_retry_acceptance()
    {
        await using var factory = await CreateAsync();
        using var admin = await SignInAsync(factory);
        var id = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@id, 'job-failed', 'coach@example.org', '{}', 'failed', 4, 'Mail relay unavailable.', @createdAt)
            """, new { id, createdAt = factory.Time.GetUtcNow() });

        using var invalid = await admin.GetAsync("/email-deliveries?status=unknown");
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var list = await admin.GetAsync("/email-deliveries?status=failed");
        var delivery = Assert.Single((await AssertJsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(id, delivery.GetProperty("id").GetGuid());
        Assert.Equal("failed", delivery.GetProperty("status").GetString());
        var path = $"/email-deliveries/{id}/retry";
        using var queued = await admin.SendAsync(HttpMethod.Post, path);
        await AssertEmptyAsync(queued, HttpStatusCode.Accepted);
        using var alreadyQueued = await admin.SendAsync(HttpMethod.Post, path);
        await AssertProblemAsync(alreadyQueued, HttpStatusCode.Conflict, "conflict");
    }

    [Fact]
    public async Task Current_member_and_settings_responses_are_admin_only_and_denials_appear_in_the_audit_page()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var admin = await ManagementSession.SignInAsync(factory, administrator);
        using var anonymous = ManagementSession.Anonymous(factory);

        using var denied = await anonymous.GetAsync("/me");
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "unauthenticated");
        using var audit = await admin.GetAsync("/access-denials");
        var denial = Assert.Single((await AssertJsonAsync(audit)).GetProperty("items").EnumerateArray());
        Assert.Equal("unauthenticated", denial.GetProperty("reason").GetString());
        Assert.Equal($"GET {ManagementSession.Prefix}/me", denial.GetProperty("operation").GetString());
        using var unauthorizedAudit = await anonymous.GetAsync("/access-denials");
        await AssertProblemAsync(unauthorizedAudit, HttpStatusCode.Unauthorized, "unauthenticated");

        using var me = await admin.GetAsync("/me");
        var member = await AssertJsonAsync(me);
        Assert.Equal(administrator.Id, member.GetProperty("id").GetGuid());
        Assert.True(member.GetProperty("notificationEmailsEnabled").GetBoolean());
        using var changed = await admin.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { enabled = false });
        var updated = await AssertJsonAsync(changed);
        Assert.Equal(administrator.Id, updated.GetProperty("id").GetGuid());
        Assert.False(updated.GetProperty("notificationEmailsEnabled").GetBoolean());
        using var coach = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Carl Coach", false));
        using var forbidden = await coach.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { enabled = true });
        await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Video_responses_document_the_list_version_and_empty_deletion()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);

        using var list = await admin.GetAsync("/videos");
        var video = Assert.Single((await AssertJsonAsync(list)).GetProperty("items").EnumerateArray());
        Assert.Equal(club.VideoId, video.GetProperty("id").GetGuid());
        Assert.Equal(club.MatchId, video.GetProperty("matchId").GetGuid());
        var path = $"/videos/{club.VideoId}";
        using var missingVersion = await admin.SendAsync(HttpMethod.Delete, path);
        await AssertProblemAsync(missingVersion, HttpStatusCode.PreconditionRequired, "precondition-required");
        using var staleVersion = await admin.SendAsync(HttpMethod.Delete, path, ifMatch: Version(video) + 1);
        await AssertProblemAsync(staleVersion, HttpStatusCode.Conflict, "conflict");
        using var deleted = await admin.SendAsync(HttpMethod.Delete, path, ifMatch: Version(video));
        await AssertEmptyAsync(deleted, HttpStatusCode.NoContent);
    }

    private async Task<PlatformFactory> CreateAsync()
    {
        var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await MediaSeed.StoreAsync(factory);
        return factory;
    }

    private static async Task<ManagementSession> SignInAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
