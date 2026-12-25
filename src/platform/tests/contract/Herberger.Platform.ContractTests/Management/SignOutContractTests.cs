using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class SignOutContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Sign_out_clears_the_management_session_cookie()
    {
        const string cookie = "__Host-herberger";
        var contract = ResponseSchemaValidator.Management;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var management = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
        var cookiesAt = new Uri("https://localhost");
        Assert.NotNull(management.Cookies.GetCookies(cookiesAt)[cookie]);

        using var signedOut = await management.SendAsync(HttpMethod.Post, "/auth/sign-out");
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        await contract.AssertMatchesAsync(signedOut);
        Assert.Empty(await signedOut.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Contains(signedOut.Headers.GetValues("Set-Cookie"), value => value.StartsWith(cookie + "=;", StringComparison.Ordinal));
        Assert.Null(management.Cookies.GetCookies(cookiesAt)[cookie]);

        using var denied = await management.GetAsync("/me");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await contract.AssertMatchesAsync(denied);
    }
}
