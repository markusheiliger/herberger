using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientAuthContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Refresh_rotates_once_and_replaying_it_revokes_all_devices()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        var original = await SignInAsync(client, member);
        var otherDevice = await SignInAsync(client, member);

        using var rotated = await client.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = original });
        await AssertResponseAsync(HttpStatusCode.OK, rotated);
        var next = (await ManagementSession.JsonAsync(rotated)).GetProperty("refreshToken").GetString();
        Assert.NotEqual(original, next);

        await AssertRefreshRejectedAsync(client, original);
        await AssertRefreshRejectedAsync(client, next);
        await AssertRefreshRejectedAsync(client, otherDevice);
    }

    [Fact]
    public async Task Logout_revokes_only_the_presented_device()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        var refreshToken = await SignInAsync(client, member);
        var otherDevice = await SignInAsync(client, member);

        using var logout = await client.SendAsync(HttpMethod.Post, "/auth/logout", new { refreshToken });
        await AssertResponseAsync(HttpStatusCode.NoContent, logout);
        await AssertRefreshRejectedAsync(client, refreshToken);
        using var refresh = await client.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = otherDevice });
        await AssertResponseAsync(HttpStatusCode.OK, refresh);
    }

    [Fact]
    public async Task Revoked_members_cannot_sign_in_refresh_or_use_an_existing_access_token()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        var refreshToken = await SignInAsync(client, member);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE id = @Id", new { member.Id });

        using var signIn = await client.SendAsync(HttpMethod.Post, "/auth/token", new { member.Email, member.Password });
        await AssertResponseAsync(HttpStatusCode.Unauthorized, signIn);
        await AssertRefreshRejectedAsync(client, refreshToken);
        using var me = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.Unauthorized, me);
    }

    [Fact]
    public async Task Me_returns_the_members_identity_and_persists_notification_preferences()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        await SignInAsync(client, member);

        using var me = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.OK, me);
        var profile = await ManagementSession.JsonAsync(me);
        Assert.Equal(member.Id, profile.GetProperty("id").GetGuid());
        Assert.Equal(member.Email, profile.GetProperty("email").GetString());
        Assert.Equal("Carl Coach", profile.GetProperty("displayName").GetString());
        Assert.False(profile.GetProperty("isAdministrator").GetBoolean());
        Assert.True(profile.GetProperty("notificationEmailsEnabled").GetBoolean());

        using var missing = await client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { });
        await AssertResponseAsync(HttpStatusCode.BadRequest, missing);
        foreach (var enabled in new[] { false, true })
        {
            using var changed = await client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { notificationEmailsEnabled = enabled });
            await AssertResponseAsync(HttpStatusCode.OK, changed);
            Assert.Equal(enabled, (await ManagementSession.JsonAsync(changed)).GetProperty("notificationEmailsEnabled").GetBoolean());
            using var persisted = await client.GetAsync("/me");
            await AssertResponseAsync(HttpStatusCode.OK, persisted);
            Assert.Equal(enabled, (await ManagementSession.JsonAsync(persisted)).GetProperty("notificationEmailsEnabled").GetBoolean());
        }
    }

    private static async Task<string> SignInAsync(ClientSession client, SeededMember member)
    {
        using var response = await client.SendAsync(HttpMethod.Post, "/auth/token", new { member.Email, member.Password });
        await AssertResponseAsync(HttpStatusCode.OK, response);
        var token = await ManagementSession.JsonAsync(response);
        Assert.Equal(3600, token.GetProperty("expiresIn").GetInt32());
        client.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        return token.GetProperty("refreshToken").GetString()!;
    }

    private static async Task AssertRefreshRejectedAsync(ClientSession client, string? refreshToken)
    {
        using var response = await client.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken });
        await AssertResponseAsync(HttpStatusCode.Unauthorized, response);
    }

    private static async Task AssertResponseAsync(HttpStatusCode status, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
