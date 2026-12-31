using System.Net;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Herberger.Platform.IntegrationTests.Hosting;

public sealed class ProxyTransportTests
{
    [Theory]
    [InlineData("192.0.2.10", "https", "/api/client/v1/probe", HttpStatusCode.OK)]
    [InlineData("192.0.2.11", "https", "/api/client/v1/probe", HttpStatusCode.BadRequest)]
    [InlineData("192.0.2.10", null, "/", HttpStatusCode.BadRequest)]
    [InlineData("192.0.2.10", "http", "/", HttpStatusCode.BadRequest)]
    [InlineData("192.0.2.11", null, "/health/live", HttpStatusCode.OK)]
    [InlineData("192.0.2.11", null, "/health/ready", HttpStatusCode.OK)]
    public async Task Only_a_trusted_peer_can_forward_https_except_for_health_probes(
        string remoteIp, string? forwardedScheme, string path, HttpStatusCode status)
    {
        var options = new HerbergerOptions { ReverseProxy = new ReverseProxyOptions { Trusted = true, TrustedPeer = "192.0.2.10" } };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.ConfigurePlatformTransport(options);
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            return next(context);
        });
        app.UsePlatformTransport(options);
        app.MapGet("/{**path}", () => "served");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (forwardedScheme is not null)
        {
            request.Headers.Add("X-Forwarded-Proto", forwardedScheme);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(status, response.StatusCode);
    }
}
