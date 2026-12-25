using System.Net;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Herberger.Platform.IntegrationTests.Hosting;

public sealed class ReverseProxyTests
{
    [Theory]
    [InlineData("::ffff:192.0.2.10", "https", 200)]
    [InlineData("192.0.2.11", "https", 400)]
    [InlineData("192.0.2.10", "http", 400)]
    public async Task Only_the_configured_peer_can_forward_https(string remoteIp, string scheme, int expectedStatus)
    {
        var options = new HerbergerOptions { ReverseProxy = new() { Trusted = true, TrustedPeer = "192.0.2.10" } };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.ConfigurePlatformTransport(options);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.UsePlatformTransport(options);
        app.MapGet("/", () => Results.Ok());
        await app.StartAsync(TestContext.Current.CancellationToken);

        var result = await app.GetTestServer().SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            context.Request.Method = "GET";
            context.Request.Path = "/";
            context.Request.Scheme = "http";
            context.Request.Headers["X-Forwarded-Proto"] = scheme;
        }, TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, result.Response.StatusCode);
    }

    [Fact]
    public void Proxy_mode_fails_closed_without_a_peer()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        var options = new HerbergerOptions { ReverseProxy = new() { Trusted = true } };
        Assert.Throws<PlatformStartupException>(() => builder.ConfigurePlatformTransport(options));
    }
}
