using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Media;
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

    [Theory]
    [InlineData(null, "initializing", "bootstrap")]
    [InlineData("running", "initializing", "bootstrap")]
    [InlineData("other", "initializing", "bootstrap")]
    [InlineData("failed", "initialization-failed", "club")]
    [InlineData("exited", "initialization-failed", "bootstrap")]
    [InlineData("malformed", "dependency-unavailable", "bootstrap")]
    public async Task Current_bootstrap_must_succeed(string? state, string status, string check)
    {
        var directory = Directory.CreateTempSubdirectory("herberger-marker-");
        try
        {
            await using var factory = await PlatformFactory.CreateAsync(
                postgres, objectStore, SmtpCaptureServer.UnreachablePort(), MarkerSettings(directory));
            if (state is not null)
            {
                WriteMarker(directory, state);
            }

            await AssertNotReadyAsync(factory, status, check);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task An_unreadable_marker_closes_an_open_gate()
    {
        var directory = Directory.CreateTempSubdirectory("herberger-marker-");
        try
        {
            await using var factory = await PlatformFactory.CreateAsync(
                postgres, objectStore, SmtpCaptureServer.UnreachablePort(), MarkerSettings(directory), migrate: false);
            Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
            WriteMarker(directory, "succeeded");
            using var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await GetReadyAsync(client)).Status);

            var path = Path.Combine(directory.FullName, "result.json");
            File.Delete(path);
            Directory.CreateDirectory(path);
            await AssertNotReadyAsync(factory, "dependency-unavailable", "bootstrap");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Postgres_outage_after_readiness_is_reported_by_the_affected_operation()
    {
        var original = new NpgsqlConnectionStringBuilder(postgres.ConnectionString);
        await using var relay = new TcpRelay(new UriBuilder("tcp", original.Host, original.Port).Uri);
        await using var prepared = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var connection = new NpgsqlConnectionStringBuilder(prepared.Dependencies.ConnectionString)
        {
            Host = relay.Endpoint.Host,
            Port = relay.Endpoint.Port,
            Timeout = 2,
        };
        await using var factory = new PlatformFactory(prepared.Dependencies with { ConnectionString = connection.ConnectionString });
        var (coach, _) = await UploadSessionTests.CoachAndMatchAsync(factory);
        using var session = await ClientSession.SignInAsync(factory, coach);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await GetReadyAsync(client)).Status);
        await relay.StopAsync();

        var response = await session.SendAsync(HttpMethod.Get, "/teams");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(response));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("dependency-unavailable", "postgres")), await GetReadyAsync(client));
    }

    private static Dictionary<string, string?> MarkerSettings(DirectoryInfo directory) => new()
    {
        ["Herberger:Bootstrap:Directory"] = directory.FullName,
        ["Herberger:Bootstrap:StartupId"] = "current",
    };

    private static void WriteMarker(DirectoryInfo directory, string state) =>
        File.WriteAllText(Path.Combine(directory.FullName, "result.json"), state == "malformed" ? "{" : JsonSerializer.Serialize(new
        {
            startup_id = state == "other" ? "previous" : "current",
            state = state == "other" ? "succeeded" : state,
            failed_step = state == "failed" ? "club" : null,
            written_at = PlatformFactory.Start,
        }));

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
            var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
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
        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var check = json.RootElement.TryGetProperty("check", out var c) ? c.GetString() : null;
        return (response.StatusCode, (json.RootElement.GetProperty("status").GetString()!, check));
    }
}
