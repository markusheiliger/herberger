using Herberger.Platform.Api.Hosting;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Hosting;

/// <summary>Every response carries the browser hardening headers; HSTS only over HTTPS (T113).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class SecurityHeadersTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/members")]
    [InlineData("/health/ready")]
    [InlineData("/api/management/v1/members")]
    [InlineData("/api/client/v1/no-such-endpoint")]
    public async Task Responses_carry_the_hardening_headers(string path)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Single(response, "Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'none'", SecurityHeaders.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Single(response, "X-Frame-Options"));
        Assert.Equal("no-referrer", Single(response, "Referrer-Policy"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"), "HSTS must not be sent over plain HTTP.");
    }

    [Fact]
    public async Task Https_responses_carry_hsts_for_a_year()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://club.example") });

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal("max-age=31536000", Single(response, "Strict-Transport-Security"));
    }

    private static string Single(HttpResponseMessage response, string name) =>
        Assert.Single(response.Headers.TryGetValues(name, out var values) ? values : response.Content.Headers.GetValues(name));
}
