extern alias AppHost;

using System.Net;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.LocalDevelopment;

/// <summary>User Story 7: one command starts the Platform's local development environment (FR-040).</summary>
public sealed class AppHostSmokeTests
{
    private static readonly string[] _platformResources = ["postgres", "rustfs", "initialize", "platform", "management-ui"];
    private static readonly string[] _foreignComponents = ["staff", "client", "detector", "render"];

    [Fact]
    public async Task Local_orchestration_initializes_then_serves_a_ready_platform_without_staff_or_client()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync(typeof(AppHost::Program), ct);
        WithoutVolumes(appHost);

        var names = appHost.Resources.Select(r => r.Name).ToList();
        Assert.All(_platformResources, name => Assert.Contains(name, names));
        Assert.DoesNotContain(names, n => _foreignComponents.Any(f => n.Contains(f, StringComparison.OrdinalIgnoreCase)));

        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();

        await notifications.WaitForResourceHealthyAsync("postgres", ct);
        await notifications.WaitForResourceHealthyAsync("rustfs", ct);

        var initialized = await notifications.WaitForResourceAsync("initialize", e => e.Snapshot.State?.Text == KnownResourceStates.Finished, ct);
        Assert.Equal(0, initialized.Snapshot.ExitCode);

        var platform = await notifications.WaitForResourceHealthyAsync("platform", ct);
        var initializedAt = Assert.IsType<DateTime>(initialized.Snapshot.StopTimeStamp);
        var startedAt = Assert.IsType<DateTime>(platform.Snapshot.StartTimeStamp);
        Assert.True(startedAt >= initializedAt, "The Platform started before initialization finished.");
        await notifications.WaitForResourceHealthyAsync("management-ui", ct);

        using var probe = app.CreateHttpClient("platform", "http");
        using var platformClient = app.CreateHttpClient("platform", "https");
        using var managementUi = app.CreateHttpClient("management-ui", "http");
        Assert.Equal(Uri.UriSchemeHttps, managementUi.BaseAddress?.Scheme);
        await AssertReadyAsync(probe, ct);
        await AssertReadyAsync(platformClient, ct);

        var managementRoute = new Uri("/api/management/v1/me", UriKind.Relative);
        using var rejected = await probe.GetAsync(managementRoute, ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        using var page = await managementUi.GetAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        using var proxied = await managementUi.GetAsync(managementRoute, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, proxied.StatusCode);
    }

    private static async Task AssertReadyAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("ready", body.RootElement.GetProperty("status").GetString());
    }

    /// <summary>Generated test secrets must never meet a developer's persisted data volumes.</summary>
    private static void WithoutVolumes(IDistributedApplicationTestingBuilder appHost)
    {
        foreach (var resource in appHost.Resources.OfType<ContainerResource>())
        {
            foreach (var mount in resource.Annotations.OfType<ContainerMountAnnotation>().ToList())
            {
                resource.Annotations.Remove(mount);
            }
        }
    }
}
