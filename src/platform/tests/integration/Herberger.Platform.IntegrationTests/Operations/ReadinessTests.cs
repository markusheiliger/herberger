using System.Net;
using System.Text.Json;
using Dapper;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task Failure_after_the_migrations_is_initialization_failed_and_serves_nothing()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Club:Name"] = "" }, migrate: false);
        var result = await factory.InitializeAsync();
        Assert.Equal(InitializeCommand.ClubStep, result.FailedStep);

        await AssertNotReadyAsync(factory, "initialization-failed", "initialization");
    }

    [Fact]
    public async Task Older_schema_version_is_initialization_failed()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        new MigrationRunner(factory.Dependencies.ConnectionString).MigrateUp(202612210001);

        await AssertNotReadyAsync(factory, "initialization-failed", "migrations");
    }

    [Fact]
    public async Task Applied_migration_query_distinguishes_absent_empty_older_and_current_versions()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        var token = TestContext.Current.CancellationToken;
        var dataSource = factory.Services.GetRequiredService<PlatformDatabase>().DataSource;
        var runner = new MigrationRunner(factory.Dependencies.ConnectionString);

        Assert.Null(await GetAppliedVersionQuery.ExecuteAsync(dataSource, token));
        const long firstVersion = 202612210001;
        runner.MigrateUp(firstVersion);
        Assert.Equal(firstVersion, await GetAppliedVersionQuery.ExecuteAsync(dataSource, token));
        runner.MigrateUp();
        Assert.Equal(MigrationRunner.LatestVersion, await GetAppliedVersionQuery.ExecuteAsync(dataSource, token));

        await using var connection = await dataSource.OpenConnectionAsync(token);
        await connection.ExecuteAsync(new CommandDefinition("""DELETE FROM app."VersionInfo";""", cancellationToken: token));
        Assert.Equal(0L, await GetAppliedVersionQuery.ExecuteAsync(dataSource, token));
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

        using var client = factory.CreateClient();
        var (status, body) = await GetReadyAsync(client);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal(("dependency-unavailable", "object-store"), body);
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
            var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());
        }
    }

    private static async Task<(HttpStatusCode Status, (string Status, string? Check) Body)> GetReadyAsync(HttpClient client)
    {
        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var check = json.RootElement.TryGetProperty("check", out var c) ? c.GetString() : null;
        return (response.StatusCode, (json.RootElement.GetProperty("status").GetString()!, check));
    }
}
