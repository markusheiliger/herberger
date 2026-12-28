extern alias AppHost;

using System.Net;
using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.LocalDevelopment;

/// <summary>User Story 7: one command starts the Platform's local development environment (FR-040).</summary>
public sealed class AppHostSmokeTests
{
    private static readonly string[] _platformResources = ["initialize", "management-ui", "platform", "postgres", "rustfs"];

    [Fact]
    public async Task Local_orchestration_initializes_then_serves_a_ready_platform_without_staff_or_client()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync(typeof(AppHost::Program), ct);
        WithoutVolumes(appHost);

        // Aspire adds hidden helpers (project builds and rebuilders) and child resources
        // (databases, npm installers); only the top-level resources are the Platform's own.
        var names = appHost.Resources
            .Where(r => r is not ParameterResource and not IResourceWithParent)
            .Where(r => !r.Annotations.OfType<HiddenAnnotation>().Any())
            .Where(r => !r.Annotations.OfType<ResourceRelationshipAnnotation>().Any(a => a.Type == "Parent"))
            .Select(r => r.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(_platformResources, names);
        foreach (var name in new[] { "postgres", "rustfs" })
        {
            var resource = Assert.Single(appHost.Resources, resource => resource.Name == name);
            Assert.True(resource.TryGetContainerImageName(out var imageName), $"No image resolved for {name}.");
            FixtureImageTests.AssertPinned(Assert.IsType<string>(imageName));
        }

        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        var notifications = app.Services.GetRequiredService<ResourceNotificationService>();

        await notifications.WaitForResourceHealthyAsync("postgres", ct);
        await notifications.WaitForResourceHealthyAsync("rustfs", ct);
        var initialized = await notifications.WaitForResourceAsync("initialize", e => e.Snapshot.State?.Text == KnownResourceStates.Finished, ct);
        Assert.Equal(0, initialized.Snapshot.ExitCode);

        var platform = await notifications.WaitForResourceHealthyAsync("platform", ct);
        var finishedAt = Assert.NotNull(initialized.Snapshot.StopTimeStamp);
        var startedAt = Assert.NotNull(platform.Snapshot.StartTimeStamp);
        Assert.True(startedAt >= finishedAt, "The Platform started before initialization finished.");
        await notifications.WaitForResourceHealthyAsync("management-ui", ct);

        using var client = app.CreateHttpClient("platform", "https");
        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal("ready", body.RootElement.GetProperty("status").GetString());

        using var ui = app.CreateHttpClient("management-ui", "http");
        var uiAddress = Assert.IsType<Uri>(ui.BaseAddress);
        Assert.Equal(Uri.UriSchemeHttps, uiAddress.Scheme);
        using var page = await ui.GetAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);

        var apiPath = new Uri("/api/management/v1/me", UriKind.Relative);
        using var direct = await client.GetAsync(apiPath, ct);
        using var proxied = await ui.GetAsync(apiPath, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, direct.StatusCode);
        Assert.Equal(direct.StatusCode, proxied.StatusCode);
        Assert.Equal(direct.Content.Headers.ContentType?.MediaType, proxied.Content.Headers.ContentType?.MediaType);

        using var probe = app.CreateHttpClient("platform", "http");
        using var health = await probe.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var cleartextApi = await probe.GetAsync(apiPath, ct);
        Assert.Equal(HttpStatusCode.BadRequest, cleartextApi.StatusCode);
        using var cleartextPage = await probe.GetAsync(new Uri("/", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.BadRequest, cleartextPage.StatusCode);

        var cleartextUiAddress = new UriBuilder(uiAddress) { Scheme = Uri.UriSchemeHttp };
        using var cleartextUi = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var rejection = await Record.ExceptionAsync(async () =>
        {
            using var rejectedPage = await cleartextUi.GetAsync(cleartextUiAddress.Uri, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rejectedPage.StatusCode);
        });
        if (rejection is not null)
        {
            Assert.IsType<HttpRequestException>(rejection);
        }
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
