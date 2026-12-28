using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

[Collection(ClientContractCollection.Name)]
public sealed class ClientAuthContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Refresh_rotates_and_reuse_revokes_all_of_the_members_refresh_tokens()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ClientSession.Anonymous(factory);
        var signedIn = await AssertResponseAsync(
            anonymous.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = member.Password }), HttpStatusCode.OK);
        var token = (await ManagementSession.JsonAsync(signedIn)).GetProperty("refreshToken").GetString();
        using var secondDevice = await ClientSession.SignInAsync(factory, member);

        var refreshed = await AssertResponseAsync(RefreshAsync(anonymous, token), HttpStatusCode.OK);
        var next = (await ManagementSession.JsonAsync(refreshed)).GetProperty("refreshToken").GetString();
        Assert.NotEqual(token, next);
        await AssertResponseAsync(RefreshAsync(anonymous, token), HttpStatusCode.Unauthorized);
        await AssertResponseAsync(RefreshAsync(anonymous, next), HttpStatusCode.Unauthorized);
        await AssertResponseAsync(RefreshAsync(anonymous, secondDevice.RefreshToken), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_without_bearer_revokes_the_refresh_token_even_after_access_expires()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        using var anonymous = ClientSession.Anonymous(factory);
        factory.Time.Advance(TimeSpan.FromMinutes(61));
        var expiredAccess = client.GetAsync("/me");
        await AssertResponseAsync(expiredAccess, HttpStatusCode.Unauthorized);
        Assert.Contains("access token is missing or not accepted. Refresh the session or sign in again",
            (await ManagementSession.JsonAsync(await expiredAccess)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var request = new { refreshToken = client.RefreshToken };
        await AssertResponseAsync(anonymous.SendAsync(HttpMethod.Post, "/auth/logout", request), HttpStatusCode.NoContent);
        await AssertResponseAsync(anonymous.SendAsync(HttpMethod.Post, "/auth/logout", request), HttpStatusCode.NoContent);
        await AssertResponseAsync(RefreshAsync(anonymous, client.RefreshToken), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Member_can_read_and_change_own_settings_without_a_precondition_until_revoked()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        using var anonymous = ClientSession.Anonymous(factory);
        var me = await AssertResponseAsync(client.GetAsync("/me"), HttpStatusCode.OK);
        Assert.Equal(member.Id, (await ManagementSession.JsonAsync(me)).GetProperty("id").GetGuid());
        await AssertResponseAsync(
            client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { notificationEmailsEnabled = false }), HttpStatusCode.OK);
        var updated = await AssertResponseAsync(client.GetAsync("/me"), HttpStatusCode.OK);
        Assert.False((await ManagementSession.JsonAsync(updated)).GetProperty("notificationEmailsEnabled").GetBoolean());

        await Seed.ExecuteAsync(factory, "UPDATE app.member SET status = 'revoked', revoked_at = @now WHERE id = @Id",
            new { member.Id, now = factory.Time.GetUtcNow() });
        await AssertResponseAsync(client.GetAsync("/me"), HttpStatusCode.Unauthorized);
        await AssertResponseAsync(RefreshAsync(anonymous, client.RefreshToken), HttpStatusCode.Unauthorized);
        await AssertResponseAsync(
            anonymous.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = member.Password }), HttpStatusCode.Unauthorized);
    }

    private static Task<HttpResponseMessage> RefreshAsync(ClientSession client, string? token) =>
        client.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = token });

    private static async Task<HttpResponseMessage> AssertResponseAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        var response = await request;
        Assert.Equal(expected, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        return response;
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
