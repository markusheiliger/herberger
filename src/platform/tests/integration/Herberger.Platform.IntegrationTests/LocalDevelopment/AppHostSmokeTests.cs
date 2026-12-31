extern alias AppHost;

using System.Net;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Herberger.Platform.Api.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Herberger.Platform.IntegrationTests.LocalDevelopment;

/// <summary>User Story 7: one command starts the Platform's local development environment (FR-040).</summary>
public sealed class AppHostSmokeTests
{
    private static readonly string[] _platformResources = ["postgres", "rustfs", "initialize", "platform", "management-ui"];
    private static readonly string[] _foreignComponents = ["staff", "client", "detector", "render"];
    private static readonly Uri _readinessPath = new("/health/ready", UriKind.Relative);
    private static readonly Uri _managementPath = new($"{ApiRoutes.Management}/me", UriKind.Relative);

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

        var platform = Assert.Single(appHost.Resources, resource => resource.Name == "platform");
        Assert.Contains(platform.Annotations.OfType<WaitAnnotation>(),
            wait => wait.Resource.Name == "initialize" && wait.WaitType == WaitType.WaitForCompletion);

        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();

        await notifications.WaitForResourceHealthyAsync("postgres", ct);
        await notifications.WaitForResourceHealthyAsync("rustfs", ct);
        var initialized = await notifications.WaitForResourceAsync("initialize", e => e.Snapshot.State?.Text == KnownResourceStates.Finished, ct);
        Assert.Equal(0, initialized.Snapshot.ExitCode);

        await notifications.WaitForResourceHealthyAsync("platform", ct);
        var managementUi = await notifications.WaitForResourceHealthyAsync("management-ui", ct);
        Assert.Equal(HealthStatus.Healthy, managementUi.Snapshot.HealthStatus);

        using var probe = app.CreateHttpClient("platform", "http");
        using var response = await probe.GetAsync(_readinessPath, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var readiness = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal("ready", readiness.RootElement.GetProperty("status").GetString());
        using var cleartextApi = await probe.GetAsync(_managementPath, ct);
        Assert.Equal(HttpStatusCode.BadRequest, cleartextApi.StatusCode);

        using var ui = app.CreateHttpClient("management-ui", "https");
        using var page = await ui.GetAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        using var proxiedApi = await ui.GetAsync(_managementPath, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, proxiedApi.StatusCode);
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
