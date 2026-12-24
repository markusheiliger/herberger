using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientAuthContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Reusing_a_rotated_refresh_token_revokes_all_sessions_for_that_member()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);

        var first = await SignInAsync(client, member);
        var independent = await SignInAsync(client, member);
        using var refreshed = await RefreshAsync(client, first.GetProperty("refreshToken").GetString());
        await AssertResponseAsync(HttpStatusCode.OK, refreshed);
        var next = (await ManagementSession.JsonAsync(refreshed)).GetProperty("refreshToken").GetString();
        Assert.NotEqual(first.GetProperty("refreshToken").GetString(), next);

        foreach (var token in new[] { first.GetProperty("refreshToken").GetString(), next, independent.GetProperty("refreshToken").GetString() })
        {
            using var denied = await RefreshAsync(client, token);
            await AssertResponseAsync(HttpStatusCode.Unauthorized, denied);
        }
    }

    [Fact]
    public async Task Logout_revokes_the_current_refresh_token_without_revoking_other_sessions()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        var current = await SignInAsync(client, member);
        var independent = await SignInAsync(client, member);
        var refreshToken = current.GetProperty("refreshToken").GetString();

        using var logout = await client.SendAsync(HttpMethod.Post, "/auth/logout", new { refreshToken });
        await AssertResponseAsync(HttpStatusCode.NoContent, logout);
        using var denied = await RefreshAsync(client, refreshToken);
        await AssertResponseAsync(HttpStatusCode.Unauthorized, denied);
        using var refreshed = await RefreshAsync(client, independent.GetProperty("refreshToken").GetString());
        await AssertResponseAsync(HttpStatusCode.OK, refreshed);
    }

    [Fact]
    public async Task Me_returns_the_member_and_persists_notification_settings()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        var token = await SignInAsync(client, member);
        client.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());

        using var me = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.OK, me);
        var profile = await ManagementSession.JsonAsync(me);
        Assert.Equal(member.Id, profile.GetProperty("id").GetGuid());
        Assert.Equal(member.Email, profile.GetProperty("email").GetString());
        Assert.True(profile.GetProperty("notificationEmailsEnabled").GetBoolean());

        using var updated = await client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { notificationEmailsEnabled = false });
        await AssertResponseAsync(HttpStatusCode.OK, updated);
        Assert.False((await ManagementSession.JsonAsync(updated)).GetProperty("notificationEmailsEnabled").GetBoolean());
        using var persisted = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.OK, persisted);
        Assert.False((await ManagementSession.JsonAsync(persisted)).GetProperty("notificationEmailsEnabled").GetBoolean());
    }

    [Fact]
    public async Task Wrong_password_and_revoked_member_credentials_get_401()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);
        using var wrongPassword = await client.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = "not the password" });
        await AssertResponseAsync(HttpStatusCode.Unauthorized, wrongPassword);
        var token = await SignInAsync(client, member);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE id = @Id", new { member.Id });

        using var signIn = await client.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = member.Password });
        await AssertResponseAsync(HttpStatusCode.Unauthorized, signIn);
        using var refreshed = await RefreshAsync(client, token.GetProperty("refreshToken").GetString());
        await AssertResponseAsync(HttpStatusCode.Unauthorized, refreshed);
        client.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        using var me = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.Unauthorized, me);
    }

    private static async Task<JsonElement> SignInAsync(ClientSession client, SeededMember member)
    {
        using var response = await client.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = member.Password });
        await AssertResponseAsync(HttpStatusCode.OK, response);
        return await ManagementSession.JsonAsync(response);
    }

    private static Task<HttpResponseMessage> RefreshAsync(ClientSession client, string? refreshToken) =>
        client.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken });

    private static async Task AssertResponseAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        Assert.Equal(expected, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
