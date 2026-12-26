using System.Net;
using System.Text.Json;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
using Microsoft.Extensions.FileProviders;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Operations;

/// <summary>
/// The Platform reports ready only after initialization succeeded; until then every API and Web UI request gets
/// <c>503 not-ready</c> (User Story 1 scenarios 2 and 5, SC-001, FR-039, FR-043).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class ReadinessTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Never_initialized_stamp_is_initializing_and_serves_nothing()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);

        await AssertNotReadyAsync(factory, "initializing", "migrations");
    }

    [Fact]
    public async Task Only_probes_bypass_initialization_and_health_paths_never_serve_the_spa()
    {
        const string index = "<html><body>Management SPA fixture</body></html>";
        var ct = TestContext.Current.CancellationToken;
        var webRoot = Directory.CreateTempSubdirectory("herberger-readiness-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(webRoot.FullName, "index.html"), index, ct);
            using var files = new PhysicalFileProvider(webRoot.FullName);
            await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
            await using var withSpa = factory.WithWebHostBuilder(builder => builder.ConfigureServices(
                (context, _) => context.HostingEnvironment.WebRootFileProvider = files));
            using var client = withSpa.CreateClient();
            var nonProbes = new[] { "/health", "/health/unknown", "/health/ready/extra", "/health/live/extra" };

            Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initializing", "migrations")), await GetReadyAsync(client));
            using var liveBefore = await client.GetAsync("/health/live", ct);
            Assert.Equal(HttpStatusCode.OK, liveBefore.StatusCode);
            Assert.Equal("Healthy", await liveBefore.Content.ReadAsStringAsync(ct));
            await AssertNotReadyProblemAsync(client, "/health/ready", HttpMethod.Post);
            foreach (var path in nonProbes)
            {
                await AssertNotReadyProblemAsync(client, path);
            }

            Assert.Equal(0, (await InitializeCommand.RunStepsAsync(withSpa.Services, ct)).ExitCode);
            Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await GetReadyAsync(client));
            using var liveAfter = await client.GetAsync("/health/live", ct);
            Assert.Equal(HttpStatusCode.OK, liveAfter.StatusCode);
            Assert.Equal(index, await client.GetStringAsync("/members", ct));
            foreach (var path in nonProbes)
            {
                using var response = await client.GetAsync(path, ct);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        finally
        {
            webRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Failed_migration_is_initialization_failed_and_serves_nothing()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        await InitializationTests.BreakTeamsMigrationAsync(factory);
        Assert.Equal(1, (await factory.InitializeAsync()).ExitCode);

        await AssertNotReadyAsync(factory, "initialization-failed", "migrations");
    }

    [Fact]
    public async Task Older_schema_version_is_initialization_failed()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        new MigrationRunner(factory.Dependencies.ConnectionString).MigrateUp(202612210001);

        await AssertNotReadyAsync(factory, "initialization-failed", "migrations");
    }

    [Fact]
    public async Task Failed_bootstrap_reports_its_step_until_initialization_is_retried_successfully()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Club:FirstAdministratorEmail"] = "" },
            migrate: false);

        Assert.Equal("club", (await factory.InitializeAsync()).FailedStep);

        await AssertNotReadyAsync(factory, "initialization-failed", "club");

        await using var retry = new PlatformFactory(factory.Dependencies);
        await AssertNotReadyAsync(retry, "initialization-failed", "club");
        Assert.Equal(0, (await retry.InitializeAsync()).ExitCode);
        using var client = retry.CreateClient();
        Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await GetReadyAsync(client));
        using var served = await client.GetAsync("/api/client/v1/no-such-endpoint", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, served.StatusCode);
    }

    [Fact]
    public async Task Unreachable_database_is_dependency_unavailable()
    {
        var unreachable = new NpgsqlConnectionStringBuilder("Host=127.0.0.1;Username=x;Password=x;Database=x;Timeout=2")
        {
            Port = SmtpCaptureServer.UnreachablePort(),
        }.ConnectionString;
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["ConnectionStrings:herberger"] = unreachable });

        await AssertNotReadyAsync(factory, "dependency-unavailable", "postgres");
    }

    [Fact]
    public async Task Unreachable_object_store_is_dependency_unavailable()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres,
            objectStore,
            SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = $"http://127.0.0.1:{SmtpCaptureServer.UnreachablePort()}" });

        await AssertNotReadyAsync(factory, "dependency-unavailable", "object-store");
    }

    [Fact]
    public async Task Initialized_stamp_is_ready_and_serves_requests()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        using var client = factory.CreateClient();

        var (status, body) = await GetReadyAsync(client);
        var api = await client.GetAsync("/api/client/v1/no-such-endpoint", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("ready", body.Status);
        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);
    }

    internal static async Task AssertNotReadyAsync(PlatformFactory factory, string expectedStatus, string expectedCheck)
    {
        using var client = factory.CreateClient();

        var (status, body) = await GetReadyAsync(client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal((expectedStatus, expectedCheck), body);

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        foreach (var path in new[] { "/", "/members", "/api/client/v1/teams", "/api/management/v1/members", "/api/staff/v1/manager/jobs/available" })
        {
            await AssertNotReadyProblemAsync(client, path);
        }
    }

    private static async Task AssertNotReadyProblemAsync(HttpClient client, string path, HttpMethod? method = null)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Headers.RetryAfter);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());
    }

    internal static async Task<(HttpStatusCode Status, (string Status, string? Check) Body)> GetReadyAsync(HttpClient client)
    {
        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var check = json.RootElement.TryGetProperty("check", out var c) ? c.GetString() : null;
        return (response.StatusCode, (json.RootElement.GetProperty("status").GetString()!, check));
    }
}
