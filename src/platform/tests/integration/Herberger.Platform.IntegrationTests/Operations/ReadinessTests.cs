using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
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
    public async Task Current_bootstrap_must_succeed_and_a_corrupt_result_closes_the_gate_again()
    {
        var directory = Directory.CreateTempSubdirectory("herberger-startup-");
        try
        {
            await using var factory = await PlatformFactory.CreateAsync(
                postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
                new Dictionary<string, string?> { ["Herberger:Bootstrap:Directory"] = directory.FullName });
            Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
            using var client = factory.CreateClient();
            await AssertNotReadyAsync(factory, "initializing", "bootstrap");

            var startupId = await File.ReadAllTextAsync(Path.Combine(directory.FullName, "startup-id"), TestContext.Current.CancellationToken);
            var marker = Path.Combine(directory.FullName, "result.json");
            await WriteMarkerAsync(marker, "previous-startup", "succeeded");
            await AssertNotReadyAsync(factory, "initializing", "bootstrap");
            await WriteMarkerAsync(marker, startupId, "running");
            await AssertNotReadyAsync(factory, "initializing", "bootstrap");
            await WriteMarkerAsync(marker, startupId, "failed", "migrations");
            await AssertNotReadyAsync(factory, "initialization-failed", "migrations");
            await WriteMarkerAsync(marker, startupId, "exited");
            await AssertNotReadyAsync(factory, "initialization-failed", "bootstrap");
            await WriteMarkerAsync(marker, startupId, "succeeded");
            Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await GetReadyAsync(client));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/client/v1/no-such-endpoint", TestContext.Current.CancellationToken)).StatusCode);

            await File.WriteAllTextAsync(marker, "{", TestContext.Current.CancellationToken);
            await AssertNotReadyAsync(factory, "dependency-unavailable", "bootstrap");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Database_outage_after_readiness_returns_a_retryable_dependency_problem()
    {
        var connection = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync());
        await using var relay = new TcpRelay(new UriBuilder("http", connection.Host, connection.Port).Uri);
        connection.Host = relay.Endpoint.Host;
        connection.Port = relay.Endpoint.Port;
        connection.Timeout = 2;
        await using var factory = new PlatformFactory(
            new PlatformDependencies(connection.ConnectionString, objectStore.Endpoint, RustFsFixture.NewBucketName(), SmtpCaptureServer.UnreachablePort()));
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await GetReadyAsync(client)).Status);

        await relay.StopAsync();
        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("dependency-unavailable", (string?)"postgres")), await GetReadyAsync(client));
        using var response = await client.PostAsJsonAsync("/api/client/v1/auth/token",
            new { email = "first.admin@example.org", password = "not-a-real-password" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(response));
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

    private static async Task AssertNotReadyAsync(PlatformFactory factory, string expectedStatus, string expectedCheck)
    {
        using var client = factory.CreateClient();

        var (status, body) = await GetReadyAsync(client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal((expectedStatus, expectedCheck), body);

        var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        foreach (var path in new[] { "/", "/members", "/api/client/v1/teams", "/api/management/v1/members", "/api/staff/v1/manager/jobs/available" })
        {
            using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());

            using var head = new HttpRequestMessage(HttpMethod.Head, path);
            using var headResponse = await client.SendAsync(head, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, headResponse.StatusCode);
            Assert.Equal(response.Headers.RetryAfter, headResponse.Headers.RetryAfter);
            Assert.Empty(await headResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
    }

    private static async Task<(HttpStatusCode Status, (string Status, string? Check) Body)> GetReadyAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var check = json.RootElement.TryGetProperty("check", out var c) ? c.GetString() : null;
        return (response.StatusCode, (json.RootElement.GetProperty("status").GetString()!, check));
    }

    private static Task WriteMarkerAsync(string path, string startupId, string state, string? step = null) =>
        File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
        {
            startup_id = startupId,
            state,
            failed_step = step,
            written_at = PlatformFactory.Start,
        }), TestContext.Current.CancellationToken);
}
