using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class SignInAndActivationContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Sign_in_returns_the_documented_member_and_secure_session_cookie()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var client = ManagementSession.Anonymous(factory);

        using var invalid = await client.SendAsync(HttpMethod.Post, "/auth/sign-in", new { email = "", member.Password });
        await AssertResponseAsync(HttpStatusCode.BadRequest, invalid);
        Assert.False(invalid.Headers.Contains("Set-Cookie"));
        using var denied = await client.SendAsync(HttpMethod.Post, "/auth/sign-in", new { member.Email, password = "wrong password" });
        await AssertResponseAsync(HttpStatusCode.Unauthorized, denied);
        Assert.False(denied.Headers.Contains("Set-Cookie"));

        using var signedIn = await client.SendAsync(HttpMethod.Post, "/auth/sign-in", new { member.Email, member.Password });
        await AssertResponseAsync(HttpStatusCode.OK, signedIn);
        Assert.Equal(member.Id, (await ManagementSession.JsonAsync(signedIn)).GetProperty("id").GetGuid());
        AssertCookie(signedIn, "__Host-herberger", httpOnly: true);

        using var me = await client.GetAsync("/me");
        await AssertResponseAsync(HttpStatusCode.OK, me);
        AssertCookie(me, "__Host-herberger-af", httpOnly: true);
        AssertCookie(me, "XSRF-TOKEN", httpOnly: false);
    }

    [Fact]
    public async Task Invitation_activation_returns_the_documented_success_and_denials()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var management = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        const string email = "invited@example.test";
        using var invitation = await management.SendAsync(HttpMethod.Post, "/members/invitations",
            new { email, displayName = "New Member", isAdministrator = false });
        Assert.Equal(HttpStatusCode.Created, invitation.StatusCode);
        var token = await Seed.QueryAsync<string>(factory,
            "SELECT model->>'token' FROM app.email_delivery WHERE template = 'invitation' AND recipient = @email", new { email });

        using var anonymous = ManagementSession.Anonymous(factory);
        var path = $"/auth/invitations/{token}/activate";
        using var invalid = await anonymous.SendAsync(HttpMethod.Post, path, new { password = "short" });
        await AssertResponseAsync(HttpStatusCode.BadRequest, invalid);
        var password = new { password = ManagementSession.DefaultPassword };
        using var activated = await anonymous.SendAsync(HttpMethod.Post, path, password);
        await AssertResponseAsync(HttpStatusCode.NoContent, activated);
        Assert.Empty(await activated.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var reused = await anonymous.SendAsync(HttpMethod.Post, path, password);
        await AssertLinkRejectedAsync(reused);
        using var unknown = await anonymous.SendAsync(HttpMethod.Post, "/auth/invitations/unknown-token/activate", password);
        await AssertLinkRejectedAsync(unknown);
    }

    [Fact]
    public async Task Password_reset_returns_the_documented_success_and_denials()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Recovery Member", false);
        using var anonymous = ManagementSession.Anonymous(factory);
        using var recovery = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { member.Email });
        await AssertResponseAsync(HttpStatusCode.Accepted, recovery);
        var token = await Seed.QueryAsync<string>(factory,
            "SELECT model->>'token' FROM app.email_delivery WHERE template = 'recovery' AND recipient = @Email", new { member.Email });

        var path = $"/auth/recovery/{token}";
        using var invalid = await anonymous.SendAsync(HttpMethod.Post, path, new { password = "short" });
        await AssertResponseAsync(HttpStatusCode.BadRequest, invalid);
        var password = new { password = "a different valid recovery password" };
        using var reset = await anonymous.SendAsync(HttpMethod.Post, path, password);
        await AssertResponseAsync(HttpStatusCode.NoContent, reset);
        Assert.Empty(await reset.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var reused = await anonymous.SendAsync(HttpMethod.Post, path, password);
        await AssertLinkRejectedAsync(reused);
        using var unknown = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery/unknown-token", password);
        await AssertLinkRejectedAsync(unknown);
    }

    private static async Task AssertLinkRejectedAsync(HttpResponseMessage response)
    {
        await AssertResponseAsync(HttpStatusCode.NotFound, response);
        var problem = await ManagementSession.JsonAsync(response);
        Assert.Equal(["detail", "status", "title", "traceId", "type"],
            problem.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("https://herberger.app/problems/not-found", problem.GetProperty("type").GetString());
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.Equal("Not found.", problem.GetProperty("title").GetString());
        Assert.Equal("This link has expired or was already used. Ask for a new one.", problem.GetProperty("detail").GetString());
    }

    private static async Task AssertResponseAsync(HttpStatusCode status, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
    }

    private static void AssertCookie(HttpResponseMessage response, string name, bool httpOnly)
    {
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith(name + "=", StringComparison.Ordinal));
        var fields = cookie.Split(';', StringSplitOptions.TrimEntries);
        Assert.True(fields[0].Length > name.Length + 1);
        Assert.Contains("secure", fields, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", fields, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("path=/", fields, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(httpOnly, fields.Contains("httponly", StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(fields, field => field.StartsWith("domain=", StringComparison.OrdinalIgnoreCase));
    }
}
