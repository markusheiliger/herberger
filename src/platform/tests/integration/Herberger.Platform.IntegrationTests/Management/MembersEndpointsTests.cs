using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Member administration through the Management API (User Story 2 scenarios 1, 3, 4 and 8; FR-008, FR-012).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MembersEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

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
    public async Task Creation_id_is_used_once_and_the_revoked_member_remains_readable()
    {
        await using var factory = await CreateAsync();
        using var session = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        var creationId = Guid.NewGuid();
        var path = $"/members/{creationId}";
        var created = await session.SendAsync(HttpMethod.Post, "/members/invitations", new { creationId, email = "first@example.org", displayName = "First" });
        await _contract.AssertMatchesAsync(created);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal($"{ManagementSession.Prefix}{path}", created.Headers.Location?.OriginalString);
        Assert.Equal(creationId, (await ManagementSession.JsonAsync(created)).GetProperty("id").GetGuid());

        var duplicate = await session.SendAsync(HttpMethod.Post, "/members/invitations", new { creationId, email = "second@example.org", displayName = "Second" });
        await _contract.AssertMatchesAsync(duplicate);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.SendAsync(HttpMethod.Post, $"{path}/revoke", ifMatch: 1)).StatusCode);

        var record = await session.GetAsync(path);
        await _contract.AssertMatchesAsync(record);
        Assert.Equal(HttpStatusCode.OK, record.StatusCode);
        Assert.Equal("\"2\"", record.Headers.ETag?.Tag);
        var member = await ManagementSession.JsonAsync(record);
        Assert.Equal("first@example.org", member.GetProperty("email").GetString());
        Assert.Equal("revoked", member.GetProperty("status").GetString());

        var eligible = await session.GetAsync("/members?eligibleForCoaching=true");
        await _contract.AssertMatchesAsync(eligible);
        Assert.Single((await ManagementSession.JsonAsync(eligible)).GetProperty("items").EnumerateArray());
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
        Assert.False((await ManagementSession.JsonAsync(next)).TryGetProperty("items", out _));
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
    public async Task Concurrent_changes_keep_one_active_administrator(bool revoke)
    {
        await using var factory = await CreateAsync();
        var first = await Seed.MemberAsync(factory, "Ada Admin", true);
        var second = await Seed.MemberAsync(factory, "Ben Admin", true);
        using var firstSession = await ManagementSession.SignInAsync(factory, first);
        using var secondSession = await ManagementSession.SignInAsync(factory, second);

        var results = await Task.WhenAll(ChangeAsync(firstSession, first.Id), ChangeAsync(secondSession, second.Id));
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        var conflict = Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
        await _contract.AssertMatchesAsync(conflict);
        Assert.Equal("https://herberger.app/problems/last-administrator", await ManagementSession.ProblemTypeAsync(conflict));

        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.member WHERE is_administrator AND status = 'active'"));

        Task<HttpResponseMessage> ChangeAsync(ManagementSession session, Guid id) => revoke
            ? session.SendAsync(HttpMethod.Post, $"/members/{id}/revoke", ifMatch: 2)
            : session.SendAsync(HttpMethod.Patch, $"/members/{id}", new { isAdministrator = false }, ifMatch: 2);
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
        var again = await session.SendAsync(HttpMethod.Post, $"/members/{coach.Id}/reinvite", ifMatch: await VersionAsync(factory, coach.Id));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("member still has access. Ask them to sign in or use password recovery",
            (await ManagementSession.JsonAsync(again)).GetProperty("detail").GetString(), StringComparison.Ordinal);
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
    public async Task Sign_out_does_not_require_a_session_or_antiforgery_header()
    {
        await using var factory = await CreateAsync();
        using var admin = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        using var raw = factory.CreateDefaultClient(new Uri("https://localhost"));
        var cookies = admin.Cookies.GetCookieHeader(new Uri("https://localhost"));
        foreach (var cookie in new[] { string.Empty, cookies })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ManagementSession.Prefix}/auth/sign-out");
            if (cookie.Length > 0)
            {
                request.Headers.Add("Cookie", cookie);
            }

            var response = await raw.SendAsync(request, TestContext.Current.CancellationToken);
            await _contract.AssertMatchesAsync(response);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Contains(response.Headers.GetValues("Set-Cookie"), value => value.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData("/auth/invitations/invalid/activate")]
    [InlineData("/auth/recovery/invalid")]
    public async Task Rejected_account_links_are_recorded_as_denials(string path)
    {
        await using var factory = await CreateAsync();
        using var anonymous = ManagementSession.Anonymous(factory);

        var response = await anonymous.SendAsync(HttpMethod.Post, path, new { password = ManagementSession.DefaultPassword });

        await _contract.AssertMatchesAsync(response);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.access_denial"));
    }

    [Fact]
    public async Task Recovery_always_returns_202_and_only_known_members_get_an_email()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ManagementSession.Anonymous(factory);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false WHERE id = @Id", new { coach.Id });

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

        using var client = await ClientSession.SignInAsync(factory, administrator);
        var response = await client.GetAsync("/teams");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var teams = (await ManagementSession.JsonAsync(response)).GetProperty("items").EnumerateArray();
        Assert.Equal(assigned.GetProperty("id").GetGuid(), Assert.Single(teams).GetProperty("id").GetGuid());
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
