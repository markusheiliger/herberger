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
    [Fact]
    public async Task Local_orchestration_initializes_then_serves_a_ready_platform_without_staff_or_client()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync(typeof(AppHost::Program), ct);
        WithoutVolumes(appHost);

        var names = appHost.Resources
            .Where(resource => resource is not (ParameterResource or PostgresDatabaseResource)
                && resource.Name != "management-ui-installer"
                && !resource.Annotations.OfType<HiddenAnnotation>().Any())
            .Select(resource => resource.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["initialize", "management-ui", "platform", "postgres", "rustfs"], names);

        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();

        await notifications.WaitForResourceHealthyAsync("postgres", ct);
        await notifications.WaitForResourceHealthyAsync("rustfs", ct);
        var initialized = await notifications.WaitForResourceAsync("initialize", e => e.Snapshot.State?.Text == KnownResourceStates.Finished, ct);
        Assert.Equal(0, initialized.Snapshot.ExitCode);

        var platform = await notifications.WaitForResourceHealthyAsync("platform", ct);
        Assert.NotNull(initialized.Snapshot.StopTimeStamp);
        Assert.NotNull(platform.Snapshot.StartTimeStamp);
        Assert.True(platform.Snapshot.StartTimeStamp >= initialized.Snapshot.StopTimeStamp, "The Platform started before initialization finished.");

        using var client = app.CreateHttpClient("platform", "http");
        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var readiness = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal("ready", readiness.RootElement.GetProperty("status").GetString());

        await notifications.WaitForResourceHealthyAsync("management-ui", ct);
        using var ui = app.CreateHttpClient("management-ui", "http");
        using var index = await ui.GetAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Equal("text/html", index.Content.Headers.ContentType?.MediaType);

        using var management = await ui.GetAsync(new Uri("/api/management/v1/me", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, management.StatusCode);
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
