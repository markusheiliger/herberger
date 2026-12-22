using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Client;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ClientTokenContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Token_returns_a_one_hour_bearer_token_and_a_refresh_token_without_a_cookie()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await MediaSeed.StoreAsync(factory);
        var member = await Seed.MemberAsync(factory, "Carl Coach", false);
        using var client = ClientSession.Anonymous(factory);

        using var response = await client.SendAsync(HttpMethod.Post, "/auth/token", new { email = member.Email, password = member.Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(response);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var body = await ManagementSession.JsonAsync(response);
        var accessToken = body.GetProperty("accessToken").GetString();
        Assert.Equal("Bearer", body.GetProperty("tokenType").GetString());
        Assert.False(string.IsNullOrWhiteSpace(accessToken));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("refreshToken").GetString()));
        Assert.Equal(3600, body.GetProperty("expiresIn").GetInt32());

        client.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var me = await client.GetAsync("/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(member.Id, (await ManagementSession.JsonAsync(me)).GetProperty("id").GetGuid());
    }
}
