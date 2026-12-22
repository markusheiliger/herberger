extern alias AppHost;

using System.Net;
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

        var initialized = await notifications.WaitForResourceAsync("initialize", e => e.Snapshot.State?.Text == KnownResourceStates.Finished, ct);
        Assert.Equal(0, initialized.Snapshot.ExitCode);

        var platform = await notifications.WaitForResourceHealthyAsync("platform", ct);
        Assert.True(platform.Snapshot.StartTimeStamp >= initialized.Snapshot.StopTimeStamp, "The Platform started before initialization finished.");
        await notifications.WaitForResourceAsync("management-ui", KnownResourceStates.Running, ct);

        using var client = app.CreateHttpClient("platform", "http");
        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("ready", await response.Content.ReadAsStringAsync(ct), StringComparison.OrdinalIgnoreCase);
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
