using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Microsoft.Net.Http.Headers;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ManagementAccountContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const string SessionCookie = "__Host-herberger";
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Sign_in_returns_the_member_and_sets_the_cookie_that_sign_out_expires()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = ManagementSession.Anonymous(factory);

        using var invalid = await SignInAsync(session, administrator.Email, string.Empty);
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var rejected = await SignInAsync(session, administrator.Email, "wrong password");
        await AssertProblemAsync(rejected, HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.False(rejected.Headers.Contains("Set-Cookie"));

        using var signedIn = await SignInAsync(session, administrator.Email, administrator.Password);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        await _contract.AssertMatchesAsync(signedIn);
        var member = await ManagementSession.JsonAsync(signedIn);
        Assert.Equal(administrator.Id, member.GetProperty("id").GetGuid());
        Assert.Equal(administrator.Email, member.GetProperty("email").GetString());
        Assert.Equal(administrator.DisplayName, member.GetProperty("displayName").GetString());
        Assert.True(member.GetProperty("isAdministrator").GetBoolean());
        var cookie = ReadSessionCookie(signedIn);
        Assert.False(string.IsNullOrWhiteSpace(cookie.Value.Value));
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(SameSiteMode.Strict, cookie.SameSite);
        Assert.Equal("/", cookie.Path.Value);
        Assert.False(cookie.Domain.HasValue);

        using var signedOut = await session.SendAsync(HttpMethod.Post, "/auth/sign-out");
        await AssertEmptyAsync(signedOut, HttpStatusCode.NoContent);
        var expiredCookie = ReadSessionCookie(signedOut);
        Assert.Empty(expiredCookie.Value.ToString());
        Assert.Equal(DateTimeOffset.UnixEpoch, expiredCookie.Expires);
        Assert.Equal("/", expiredCookie.Path.Value);
        using var afterSignOut = await session.GetAsync("/me");
        await AssertProblemAsync(afterSignOut, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Fact]
    public async Task Invitation_activation_returns_empty_success_and_rejects_reuse()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var admin = await ManagementSession.SignInAsync(factory, administrator);
        const string email = "invited.coach@example.org";
        using var invitation = await admin.SendAsync(
            HttpMethod.Post, "/members/invitations", new { email, displayName = "Invited Coach", isAdministrator = false });
        Assert.Equal(HttpStatusCode.Created, invitation.StatusCode);
        var token = await QueuedTokenAsync(factory, "invitation", email);
        var path = $"/auth/invitations/{token}/activate";
        using var anonymous = ManagementSession.Anonymous(factory);

        using var invalid = await anonymous.SendAsync(HttpMethod.Post, path, new { password = "" });
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        using var activated = await anonymous.SendAsync(HttpMethod.Post, path, new { password = ManagementSession.DefaultPassword });
        await AssertEmptyAsync(activated, HttpStatusCode.NoContent);
        using var reused = await anonymous.SendAsync(HttpMethod.Post, path, new { password = ManagementSession.DefaultPassword });
        await AssertProblemAsync(reused, HttpStatusCode.NotFound, "not-found");
        using var signedIn = await SignInAsync(anonymous, email, ManagementSession.DefaultPassword);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task Recovery_returns_the_same_acceptance_for_any_address_and_an_empty_password_reset()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var anonymous = ManagementSession.Anonymous(factory);

        using var unknown = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = "unknown@example.org" });
        using var known = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = member.Email });
        foreach (var response in new[] { unknown, known })
        {
            await AssertEmptyAsync(response, HttpStatusCode.Accepted);
            Assert.Null(response.Headers.Location);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }

        var token = await QueuedTokenAsync(factory, "recovery", member.Email);
        var path = $"/auth/recovery/{token}";
        using var invalid = await anonymous.SendAsync(HttpMethod.Post, path, new { password = "" });
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation-failed");
        const string password = "a brand new long password";
        using var reset = await anonymous.SendAsync(HttpMethod.Post, path, new { password });
        await AssertEmptyAsync(reset, HttpStatusCode.NoContent);
        using var reused = await anonymous.SendAsync(HttpMethod.Post, path, new { password });
        await AssertProblemAsync(reused, HttpStatusCode.NotFound, "not-found");
        using var signedIn = await SignInAsync(anonymous, member.Email, password);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    private static Task<HttpResponseMessage> SignInAsync(ManagementSession session, string email, string password) =>
        session.SendAsync(HttpMethod.Post, "/auth/sign-in", new { email, password });

    private static SetCookieHeaderValue ReadSessionCookie(HttpResponseMessage response) =>
        Assert.Single(SetCookieHeaderValue.ParseList(response.Headers.GetValues("Set-Cookie").ToList()), c => c.Name.Value == SessionCookie);

    private static Task<string> QueuedTokenAsync(PlatformFactory factory, string template, string email) =>
        Seed.QueryAsync<string>(
            factory,
            "SELECT model->>'token' FROM app.email_delivery WHERE template = @template AND recipient = @email",
            new { template, email });

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string slug)
    {
        Assert.Equal(status, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        Assert.Equal($"https://herberger.app/problems/{slug}", await ManagementSession.ProblemTypeAsync(response));
    }

    private static async Task AssertEmptyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Null(response.Content.Headers.ContentType);
    }

    private async Task<PlatformFactory> CreateAsync()
    {
        var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await MediaSeed.StoreAsync(factory);
        return factory;
    }
}
