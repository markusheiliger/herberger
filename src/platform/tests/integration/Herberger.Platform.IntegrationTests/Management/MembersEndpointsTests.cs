using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Member administration through the Management API (User Story 2 scenarios 1, 3, 4 and 8; FR-008, FR-012).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MembersEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Creation_id_is_used_and_revoked_member_is_readable_but_not_eligible()
    {
        await using var factory = await CreateAsync();
        using var session = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        var creationId = Guid.NewGuid();
        var path = $"/members/{creationId}";
        var created = await session.SendAsync(HttpMethod.Post, "/members/invitations",
            new { creationId, email = "original@example.org", displayName = "Original" });
        await _contract.AssertMatchesAsync(created);
        Assert.Equal(creationId, (await ManagementSession.JsonAsync(created)).GetProperty("id").GetGuid());
        Assert.Equal(ManagementSession.Prefix + path, created.Headers.Location?.OriginalString);
        var duplicate = await session.SendAsync(HttpMethod.Post, "/members/invitations",
            new { creationId, email = "different@example.org", displayName = "Different" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await _contract.AssertMatchesAsync(duplicate);
        var revoked = await session.SendAsync(HttpMethod.Post, path + "/revoke", ifMatch: 1);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var read = await session.GetAsync(path);
        await _contract.AssertMatchesAsync(read);
        Assert.Equal(revoked.Headers.ETag, read.Headers.ETag);
        var member = await ManagementSession.JsonAsync(read);
        Assert.Equal("revoked", member.GetProperty("status").GetString());
        Assert.Equal("Original", member.GetProperty("displayName").GetString());
        var eligible = await session.GetAsync("/members?eligibleForCoaching=true");
        await _contract.AssertMatchesAsync(eligible);
        Assert.DoesNotContain((await ManagementSession.JsonAsync(eligible)).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == creationId);
    }

    [Fact]
    public async Task Sign_out_clears_the_session_without_an_antiforgery_header_and_is_idempotent()
    {
        await using var factory = await CreateAsync();
        using var session = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        session.Cookies.GetCookies(new Uri("https://localhost"))["XSRF-TOKEN"]!.Expired = true;
        for (var i = 0; i < 2; i++)
        {
            var response = await session.SendAsync(HttpMethod.Post, "/auth/sign-out");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            await _contract.AssertMatchesAsync(response);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/members")).StatusCode);
    }

    [Theory]
    [InlineData("/auth/invitations/invalid-token/activate")]
    [InlineData("/auth/recovery/invalid-token")]
    public async Task Rejected_link_is_audited_without_logging_the_token(string path)
    {
        await using var factory = await CreateAsync();
        using var anonymous = ManagementSession.Anonymous(factory);
        var response = await anonymous.SendAsync(HttpMethod.Post, path, new { password = ManagementSession.DefaultPassword });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        var operation = await Seed.QueryAsync<string>(factory, "SELECT operation FROM app.access_denial");
        Assert.DoesNotContain("invalid-token", operation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invitation_is_queued_and_activation_grants_exactly_the_requested_access(bool isAdministrator)
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", isAdministrator: true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var email = $"new.{Guid.NewGuid():N}@example.org";

        var invited = await session.SendAsync(HttpMethod.Post, "/members/invitations", new { email, displayName = "New Member", isAdministrator });
        await _contract.AssertMatchesAsync(invited);
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        Assert.Equal("invited", (await ManagementSession.JsonAsync(invited)).GetProperty("status").GetString());

        var token = await InvitationTokenAsync(factory, email);
        using var anonymous = ManagementSession.Anonymous(factory);
        var activated = await anonymous.SendAsync(HttpMethod.Post, $"/auth/invitations/{token}/activate", new { password = ManagementSession.DefaultPassword });
        Assert.Equal(HttpStatusCode.NoContent, activated.StatusCode);

        var reused = await anonymous.SendAsync(HttpMethod.Post, $"/auth/invitations/{token}/activate", new { password = ManagementSession.DefaultPassword });
        Assert.Equal(HttpStatusCode.NotFound, reused.StatusCode);

        var newMember = new SeededMember(Guid.Empty, email, "New Member", ManagementSession.DefaultPassword);
        using var newSession = await ManagementSession.SignInAsync(factory, newMember);
        var members = await newSession.GetAsync("/members");
        Assert.Equal(isAdministrator ? HttpStatusCode.OK : HttpStatusCode.Forbidden, members.StatusCode);
    }

    [Fact]
    public async Task Inviting_an_existing_email_address_is_a_conflict()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", isAdministrator: true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);

        var response = await session.SendAsync(HttpMethod.Post, "/members/invitations", new { email = administrator.Email.ToUpperInvariant(), displayName = "Copy" });

        await _contract.AssertMatchesAsync(response);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_invitation_lists_each_field()
    {
        await using var factory = await CreateAsync();
        using var session = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));

        var response = await session.SendAsync(HttpMethod.Post, "/members/invitations", new { email = "nope", displayName = "" });

        await _contract.AssertMatchesAsync(response);
        var errors = (await ManagementSession.JsonAsync(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("displayName", out _));
    }

    [Fact]
    public async Task Revocation_rejects_the_members_next_request()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var other = await Seed.MemberAsync(factory, "Ben Admin", true);
        using var adminSession = await ManagementSession.SignInAsync(factory, administrator);
        using var otherSession = await ManagementSession.SignInAsync(factory, other);
        Assert.Equal(HttpStatusCode.OK, (await otherSession.GetAsync("/members")).StatusCode);

        var revoked = await adminSession.SendAsync(HttpMethod.Post, $"/members/{other.Id}/revoke", ifMatch: await VersionAsync(factory, other.Id));
        await _contract.AssertMatchesAsync(revoked);
        Assert.Equal("revoked", (await ManagementSession.JsonAsync(revoked)).GetProperty("status").GetString());

        var next = await otherSession.GetAsync("/members");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        var signIn = await ManagementSession.Anonymous(factory).SendAsync(HttpMethod.Post, "/auth/sign-in", new { email = other.Email, password = other.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
    }

    [Fact]
    public async Task Removing_administrator_access_takes_effect_on_the_next_request()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var other = await Seed.MemberAsync(factory, "Ben Admin", true);
        using var adminSession = await ManagementSession.SignInAsync(factory, administrator);
        using var otherSession = await ManagementSession.SignInAsync(factory, other);

        var demoted = await adminSession.SendAsync(HttpMethod.Patch, $"/members/{other.Id}", new { isAdministrator = false }, await VersionAsync(factory, other.Id));

        await _contract.AssertMatchesAsync(demoted);
        Assert.False((await ManagementSession.JsonAsync(demoted)).GetProperty("isAdministrator").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherSession.GetAsync("/members")).StatusCode);
    }

    [Fact]
    public async Task Member_without_administrator_access_is_told_whom_to_contact()
    {
        await using var factory = await CreateAsync();
        await Seed.MemberAsync(factory, "Ada Admin", true);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var session = await ManagementSession.SignInAsync(factory, coach);

        var response = await session.GetAsync("/members");

        await _contract.AssertMatchesAsync(response);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await ManagementSession.JsonAsync(response);
        Assert.Contains("Ada Admin", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("@", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Last_administrator_cannot_be_demoted_or_revoked()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var version = await VersionAsync(factory, administrator.Id);

        var demote = await session.SendAsync(HttpMethod.Patch, $"/members/{administrator.Id}", new { isAdministrator = false }, version);
        var revoke = await session.SendAsync(HttpMethod.Post, $"/members/{administrator.Id}/revoke", ifMatch: version);

        foreach (var response in new[] { demote, revoke })
        {
            await _contract.AssertMatchesAsync(response);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("https://herberger.app/problems/last-administrator", await ManagementSession.ProblemTypeAsync(response));
        }

        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.member WHERE is_administrator AND status = 'active'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_demotions_or_revocations_keep_one_active_administrator(bool revoke)
    {
        await using var factory = await CreateAsync();
        var first = await Seed.MemberAsync(factory, "Ada Admin", true);
        var second = await Seed.MemberAsync(factory, "Ben Admin", true);
        using var firstSession = await ManagementSession.SignInAsync(factory, first);
        using var secondSession = await ManagementSession.SignInAsync(factory, second);

        async Task<HttpResponseMessage> ChangeSelfAsync(ManagementSession session, Guid id)
        {
            var version = await VersionAsync(factory, id);
            return revoke
                ? await session.SendAsync(HttpMethod.Post, $"/members/{id}/revoke", ifMatch: version)
                : await session.SendAsync(HttpMethod.Patch, $"/members/{id}", new { isAdministrator = false }, version);
        }

        var responses = await Task.WhenAll(ChangeSelfAsync(firstSession, first.Id), ChangeSelfAsync(secondSession, second.Id));
        var rejected = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        await _contract.AssertMatchesAsync(rejected);
        Assert.Equal("https://herberger.app/problems/last-administrator", await ManagementSession.ProblemTypeAsync(rejected));

        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.member WHERE is_administrator AND status = 'active'"));
    }

    [Fact]
    public async Task Updates_need_the_current_version()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var session = await ManagementSession.SignInAsync(factory, administrator);

        var missing = await session.SendAsync(HttpMethod.Patch, $"/members/{coach.Id}", new { isAdministrator = true });
        var stale = await session.SendAsync(HttpMethod.Patch, $"/members/{coach.Id}", new { isAdministrator = true }, 999);

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        await _contract.AssertMatchesAsync(stale);
    }

    [Fact]
    public async Task Revoked_member_can_be_invited_again()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false, Domain.Members.MemberStatus.Revoked);
        using var session = await ManagementSession.SignInAsync(factory, administrator);

        var response = await session.SendAsync(HttpMethod.Post, $"/members/{coach.Id}/reinvite", ifMatch: await VersionAsync(factory, coach.Id));

        await _contract.AssertMatchesAsync(response);
        Assert.Equal("invited", (await ManagementSession.JsonAsync(response)).GetProperty("status").GetString());
        Assert.NotNull(await InvitationTokenAsync(factory, coach.Email));
    }

    [Fact]
    public async Task Members_list_is_paged()
    {
        await using var factory = await CreateAsync();
        using var session = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        await Seed.MemberAsync(factory, "Carl Coach", false);
        await Seed.MemberAsync(factory, "Dana Coach", false);

        var first = await session.GetAsync("/members?limit=2");
        await _contract.AssertMatchesAsync(first);
        var cursor = (await ManagementSession.JsonAsync(first)).GetProperty("nextCursor").GetString();
        var second = await session.GetAsync($"/members?limit=2&cursor={cursor}");

        Assert.Equal(2, (await ManagementSession.JsonAsync(first)).GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await ManagementSession.JsonAsync(second)).GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, (await ManagementSession.JsonAsync(second)).GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Recovery_always_returns_202_and_only_known_members_get_an_email()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ManagementSession.Anonymous(factory);

        var unknown = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = "nobody@example.org" });
        var known = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = coach.Email });

        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.email_delivery WHERE template = 'recovery'"));

        var token = await Seed.QueryAsync<string>(factory, "SELECT model->>'token' FROM app.email_delivery WHERE template = 'recovery'");
        var reset = await anonymous.SendAsync(HttpMethod.Post, $"/auth/recovery/{token}", new { password = "a brand new long password" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        var signIn = await anonymous.SendAsync(HttpMethod.Post, "/auth/sign-in", new { email = coach.Email, password = "a brand new long password" });
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
    }

    [Fact]
    public async Task Repeated_wrong_passwords_lock_the_account()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ManagementSession.Anonymous(factory);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await anonymous.SendAsync(HttpMethod.Post, "/auth/sign-in", new { email = coach.Email, password = "wrong password!" });
        }

        var correct = await anonymous.SendAsync(HttpMethod.Post, "/auth/sign-in", new { email = coach.Email, password = coach.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
    }

    [Fact]
    public async Task Administrator_assigned_to_one_team_reaches_exactly_that_team_as_a_coach()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var assigned = await ManagementSession.JsonAsync(await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 12" }));
        await session.SendAsync(HttpMethod.Post, "/teams", new { name = "Under 14" });
        await session.SendAsync(
            HttpMethod.Put, $"/teams/{assigned.GetProperty("id").GetGuid()}/coaches", new { memberIds = new[] { administrator.Id } }, assigned.GetProperty("version").GetInt32());

        // Client endpoints arrive with User Story 3 (T077); they use this query for team scope.
        var teams = await factory.Services.GetRequiredService<PlatformDatabase>().ReadAsync(
            s => new ListTeamsQuery(administrator.Id, new PageRequest(50, null)).ExecuteAsync(s, TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        Assert.Equal(["Under 12"], teams.Items.Select(t => t.Name));
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    internal static Task<int> VersionAsync(PlatformFactory factory, Guid memberId) =>
        Seed.QueryAsync<int>(factory, "SELECT version FROM app.member WHERE id = @memberId", new { memberId });

    private static Task<string?> InvitationTokenAsync(PlatformFactory factory, string email) =>
        Seed.QueryAsync<string?>(
            factory,
            "SELECT model->>'token' FROM app.email_delivery WHERE template = 'invitation' AND recipient = @email ORDER BY created_at DESC LIMIT 1",
            new { email });
}
