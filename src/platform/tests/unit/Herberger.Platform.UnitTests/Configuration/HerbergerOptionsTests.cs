using Herberger.Platform.Api.Configuration;

namespace Herberger.Platform.UnitTests.Configuration;

public sealed class HerbergerOptionsTests
{
    [Theory]
    [InlineData("https://club.example", true)]
    [InlineData("https://club.example:8443/", true)]
    [InlineData("http://club.example", false)]
    [InlineData("https://club.example/prefix/..", false)]
    [InlineData("https://club.example//", false)]
    [InlineData("https://club.example/?", false)]
    [InlineData("https://club.example/#", false)]
    [InlineData("https://operator@club.example", false)]
    [InlineData(null, false)]
    public void Public_base_url_is_an_https_origin(string? url, bool accepted) =>
        Assert.Equal(accepted, HerbergerOptions.IsHttpsOrigin(url));

    [Theory]
    [InlineData("/invitations/secret", "/invitations/***")]
    [InlineData("/api/management/v1/auth/invitations/secret/activate", "/api/management/v1/auth/invitations/***/activate")]
    [InlineData("/recovery/secret", "/recovery/***")]
    public void Tokens_in_request_paths_are_redacted(string path, string expected) =>
        Assert.Equal(expected, new SecretRedactor([]).Redact(path));
}
