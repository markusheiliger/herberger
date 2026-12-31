using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientAuthContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Client;

    [Fact]
    public async Task Reuse_of_a_rotated_token_revokes_every_refresh_token()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ClientSession.Anonymous(factory);
        using var otherSession = await ClientSession.SignInAsync(factory, coach);
        var wrongPassword = await anonymous.SendAsync(HttpMethod.Post, "/auth/token", new { email = coach.Email, password = "not the password" });
        await _contract.AssertMatchesAsync(wrongPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        var issued = await anonymous.SendAsync(HttpMethod.Post, "/auth/token", new { email = coach.Email, password = coach.Password });
        await _contract.AssertMatchesAsync(issued);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var refreshToken = (await ManagementSession.JsonAsync(issued)).GetProperty("refreshToken").GetString();

        var refreshed = await anonymous.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken });
        await _contract.AssertMatchesAsync(refreshed);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var next = (await ManagementSession.JsonAsync(refreshed)).GetProperty("refreshToken").GetString();
        Assert.NotEqual(refreshToken, next);

        foreach (var token in new[] { refreshToken, next, otherSession.RefreshToken })
        {
            var denied = await anonymous.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = token });
            await _contract.AssertMatchesAsync(denied);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
    }

    [Fact]
    public async Task Logout_without_a_bearer_revokes_the_refresh_token_after_the_access_token_expires()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var anonymous = ClientSession.Anonymous(factory);
        using var otherSession = await ClientSession.SignInAsync(factory, coach);
        factory.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/me")).StatusCode);

        var refreshToken = client.RefreshToken;
        for (var i = 0; i < 2; i++)
        {
            var logout = await anonymous.SendAsync(HttpMethod.Post, "/auth/logout", new { refreshToken });
            await _contract.AssertMatchesAsync(logout);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        var denied = await anonymous.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken });
        await _contract.AssertMatchesAsync(denied);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var otherRefresh = await anonymous.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = otherSession.RefreshToken });
        await _contract.AssertMatchesAsync(otherRefresh);
        Assert.Equal(HttpStatusCode.OK, otherRefresh.StatusCode);
    }

    [Fact]
    public async Task Members_can_update_notification_settings_without_if_match_but_revoked_members_get_401()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var anonymous = ClientSession.Anonymous(factory);

        var me = await client.GetAsync("/me");
        await _contract.AssertMatchesAsync(me);
        Assert.Equal(coach.Id, (await ManagementSession.JsonAsync(me)).GetProperty("id").GetGuid());

        var patch = await client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { notificationEmailsEnabled = false });
        await _contract.AssertMatchesAsync(patch);
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        Assert.False((await ManagementSession.JsonAsync(await client.GetAsync("/me"))).GetProperty("notificationEmailsEnabled").GetBoolean());

        await Seed.ExecuteAsync(factory, "UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE id = @Id", new { coach.Id });
        foreach (var response in new[]
        {
            await client.GetAsync("/me"),
            await anonymous.SendAsync(HttpMethod.Post, "/auth/token", new { email = coach.Email, password = coach.Password }),
            await anonymous.SendAsync(HttpMethod.Post, "/auth/refresh", new { refreshToken = client.RefreshToken }),
        })
        {
            await _contract.AssertMatchesAsync(response);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
