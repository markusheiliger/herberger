using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Amazon.Runtime;
using Herberger.Platform.Api.Hosting;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Readiness;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
    public async Task Readiness_gate_responses_match_the_api_contracts()
    {
        const string id = "00000000-0000-0000-0000-000000000001";
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        // Use the real HTTP transport, which suppresses the response body for HEAD.
        factory.UseKestrel(0);
        using var client = factory.CreateClient();

        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initializing", "migrations")), await GetReadyAsync(client));
        await AssertNotReadyProblemAsync(client, "/api/client/v1/auth/token", HttpMethod.Post, ResponseSchemaValidator.Client);
        await AssertNotReadyProblemAsync(client, "/api/management/v1/auth/recovery", HttpMethod.Post, ResponseSchemaValidator.Management);
        await AssertNotReadyProblemAsync(client, "/api/staff/v1/manager/jobs/available", HttpMethod.Get, ResponseSchemaValidator.Staff);
        await AssertNotReadyProblemAsync(client, $"/api/client/v1/videos/{id}/playback", HttpMethod.Head, ResponseSchemaValidator.Client);
        await AssertNotReadyProblemAsync(client, $"/api/client/v1/artifacts/{id}", HttpMethod.Head, ResponseSchemaValidator.Client);
        await AssertNotReadyProblemAsync(client, $"/api/staff/v1/job/inputs/{id}", HttpMethod.Head, ResponseSchemaValidator.Staff);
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

    [Theory]
    [InlineData(true, "permission denied")]
    [InlineData(false, "I/O error")]
    public async Task Invalid_or_unreadable_bootstrap_status_gates_requests_and_logs_only_safe_context(bool denied, string reason)
    {
        const string path = "/private/bootstrap/status";
        const string attempt = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string previousAttempt = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string currentStatus = attempt + ":succeeded";
        var ct = TestContext.Current.CancellationToken;
        var logger = new ProbeLogger<ReadinessGate>();
        Func<string, string> read = file => throw new FileNotFoundException(file);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(_ => new ReadinessGate(new PostgresProbe(() => { }), logger,
            () => InitializationStatusFile.Read(logger, path, attempt, read)));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<ReadinessMiddleware>();
        app.MapReadiness();
        app.MapGet("/", () => Results.Ok());
        await app.StartAsync(ct);
        using var client = app.GetTestClient();

        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initializing", "bootstrap")), await GetReadyAsync(client));
        await AssertNotReadyProblemAsync(client, "/");
        Assert.Empty(logger.Entries);

        read = _ => currentStatus;
        Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await GetReadyAsync(client));
        using var initiallyServed = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.OK, initiallyServed.StatusCode);

        read = file => throw (denied
            ? new UnauthorizedAccessException($"{file}: {currentStatus}")
            : new IOException($"{file}: {currentStatus}"));
        await AssertNotReadyProblemAsync(client, "/");
        var diagnostic = ($"The bootstrap status file could not be read: {reason}", (Exception?)null);
        Assert.Equal(diagnostic, Assert.Single(logger.Entries));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("dependency-unavailable", "bootstrap")), await GetReadyAsync(client));
        Assert.Equal(new[] { diagnostic, diagnostic }, logger.Entries);

        foreach (var staleState in new[] { "succeeded", "process-exit" })
        {
            read = _ => $"{previousAttempt}:{staleState}";
            Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initializing", "bootstrap")), await GetReadyAsync(client));
            await AssertNotReadyProblemAsync(client, "/");
        }

        Assert.Equal(new[] { diagnostic, diagnostic }, logger.Entries);

        logger.Entries.Clear();
        read = _ => attempt + ":process-exit";
        Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initialization-failed", "process-exit")), await GetReadyAsync(client));
        await AssertNotReadyProblemAsync(client, "/");
        Assert.Empty(logger.Entries);

        var malformedDiagnostic = ("The bootstrap status file contains a malformed status.", (Exception?)null);
        foreach (var malformed in new[] { "private contents", "invalid-attempt:succeeded", attempt + ":private state", previousAttempt + ":" })
        {
            logger.Entries.Clear();
            read = _ => malformed;
            await AssertNotReadyProblemAsync(client, "/");
            Assert.Equal((HttpStatusCode.ServiceUnavailable, ("initialization-failed", "bootstrap")), await GetReadyAsync(client));
            Assert.Equal(new[] { malformedDiagnostic, malformedDiagnostic }, logger.Entries);
        }

        read = _ => currentStatus;
        Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await GetReadyAsync(client));
        using var recovered = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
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

    [Theory]
    [InlineData("socket", "socket error ConnectionRefused")]
    [InlineData("timeout", "timed out")]
    [InlineData("shutdown", "SQLSTATE 57P01")]
    public async Task Postgres_outage_withholds_readiness_and_logs_only_safe_context(string failure, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        const string sensitive = "private connection details";
        var probe = new PostgresProbe(() => throw failure switch
        {
            "socket" => new NpgsqlException(sensitive, new SocketException((int)SocketError.ConnectionRefused)),
            "timeout" => new NpgsqlException(sensitive, new TimeoutException(sensitive)),
            _ => new PostgresException(sensitive, "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown),
        });
        var logger = new ProbeLogger<ReadinessGate>();
        using var gate = new ReadinessGate(probe, logger);

        Assert.Equal(new ReadinessReport("dependency-unavailable", "postgres"), await gate.CheckAsync(ct));
        Assert.False(await gate.AllowsRequestsAsync(ct));
        Assert.Equal(0, probe.ObjectStoreChecks);
        Assert.Equal(($"The PostgreSQL readiness probe failed: {reason}", null), Assert.Single(logger.Entries));

        probe.Check = () => { };
        Assert.True((await gate.CheckAsync(ct)).IsReady);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unexpected_postgres_probe_failure_surfaces(bool sqlError)
    {
        var ct = TestContext.Current.CancellationToken;
        var fault = sqlError
            ? new PostgresException("Broken readiness query", "ERROR", "ERROR", PostgresErrorCodes.UndefinedColumn)
            : new NpgsqlException("Broken readiness probe");
        var probe = new PostgresProbe(() => throw fault);
        var logger = new ProbeLogger<ReadinessGate>();
        using var gate = new ReadinessGate(probe, logger);

        Assert.Same(fault, await Record.ExceptionAsync(() => gate.CheckAsync(ct)));
        Assert.False(gate.Last.IsReady);
        Assert.Equal(0, probe.ObjectStoreChecks);
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.AdminShutdown, HttpStatusCode.ServiceUnavailable, "dependency-unavailable")]
    [InlineData(PostgresErrorCodes.TooManyConnections, HttpStatusCode.ServiceUnavailable, "dependency-unavailable")]
    [InlineData(PostgresErrorCodes.UndefinedColumn, HttpStatusCode.InternalServerError, "unexpected")]
    public async Task Postgres_failures_after_readiness_are_only_retryable_for_outages(
        string sqlState, HttpStatusCode expectedStatus, string problemType)
    {
        const string sensitive = "private database details";
        var ct = TestContext.Current.CancellationToken;
        await using var dependencies = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var logger = new ProbeLogger<DependencyFailureHandler>();
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
            services.AddSingleton<ILogger<DependencyFailureHandler>>(logger));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var member = await Seed.MemberAsync(factory, "Database error member", isAdministrator: true);
        Assert.Equal(HttpStatusCode.OK, (await GetReadyAsync(client)).Status);
        using var signedIn = await client.PostAsJsonAsync("/api/management/v1/auth/sign-in", new { member.Email, member.Password }, ct);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);

        // Only the member query faults; the readiness probe can still reach PostgreSQL.
        await Seed.ExecuteAsync(factory, $"""
            CREATE FUNCTION app.fail_member_query() RETURNS boolean LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION '{sensitive}' USING ERRCODE = '{sqlState}';
            END;
            $$;
            ALTER TABLE app.member RENAME TO member_before_fault;
            CREATE VIEW app.member AS SELECT * FROM app.member_before_fault WHERE app.fail_member_query();
            """);
        using var response = await client.PostAsJsonAsync("/api/management/v1/auth/sign-in", new { member.Email, member.Password }, ct);
        Assert.Equal(expectedStatus, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain(sensitive, body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        Assert.Equal($"https://herberger.app/problems/{problemType}", document.RootElement.GetProperty("type").GetString());
        Assert.Contains("try again", document.RootElement.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        if (expectedStatus == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
            Assert.Equal(($"A Platform request hit a dependency outage: SQLSTATE {sqlState}", null), Assert.Single(logger.Entries));
        }
        else
        {
            Assert.Null(response.Headers.RetryAfter);
            Assert.Empty(logger.Entries);
        }
    }

    [Fact]
    public async Task Postgres_timeout_does_not_mask_caller_cancellation()
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var probe = new PostgresProbe(() =>
        {
            caller.Cancel();
            throw new NpgsqlException("Probe timed out", new TimeoutException());
        });
        var logger = new ProbeLogger<ReadinessGate>();
        using var gate = new ReadinessGate(probe, logger);

        var cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.CheckAsync(caller.Token));
        Assert.Equal(caller.Token, cancellation.CancellationToken);
        Assert.Equal(0, probe.ObjectStoreChecks);
        Assert.Empty(logger.Entries);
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
    public async Task Object_store_denial_is_retryable_and_logs_only_safe_context()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await using var source = NpgsqlDataSource.Create(factory.Dependencies.ConnectionString);
        var transport = new ProbeTransport(() => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<Error><Code>AccessDenied</Code><Message>private-endpoint</Message></Error>"),
        });
        using var storage = ProbeStorage(factory, transport);
        var logger = new ProbeLogger<DependencyReadinessProbe>();
        using var gate = new ReadinessGate(new DependencyReadinessProbe(new PlatformDatabase(source), storage, logger),
            NullLogger<ReadinessGate>.Instance);

        Assert.Equal(new ReadinessReport("dependency-unavailable", "object-store"), await gate.CheckAsync(ct));
        Assert.Equal(("The object-store readiness probe failed: HTTP 403", null), Assert.Single(logger.Entries));

        transport.Respond = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<LocationConstraint>us-east-1</LocationConstraint>"),
        };
        Assert.True((await gate.CheckAsync(ct)).IsReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_deadline_is_retryable_but_caller_cancellation_propagates(bool cancelCaller)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await using var source = NpgsqlDataSource.Create(factory.Dependencies.ConnectionString);
        var pause = new StorageRequestPause(_ => true);
        using var storage = ProbeStorage(factory, pause);
        var logger = new ProbeLogger<DependencyReadinessProbe>();
        using var gate = new ReadinessGate(new DependencyReadinessProbe(new PlatformDatabase(source), storage, logger),
            NullLogger<ReadinessGate>.Instance);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);

        pause.Arm();
        var check = gate.CheckAsync(caller.Token);
        await pause.Paused.WaitAsync(TimeSpan.FromSeconds(10), ct);
        if (cancelCaller)
        {
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
            Assert.Empty(logger.Entries);
        }
        else
        {
            factory.Time.Advance(TimeSpan.FromSeconds(3));
            Assert.Equal(new ReadinessReport("dependency-unavailable", "object-store"), await check.WaitAsync(TimeSpan.FromSeconds(10), ct));
            Assert.Equal(("The object-store readiness probe failed: probe timed out", null), Assert.Single(logger.Entries));
        }
    }

    [Fact]
    public async Task Unexpected_object_store_failure_surfaces_safely_from_http_and_readiness_watcher()
    {
        var ct = TestContext.Current.CancellationToken;
        const string privatePath = "/private/media/source.mkv";
        const string safeFailure = "Object-store readiness probe failed: InvalidOperationException";
        static InvalidOperationException ProbeFailure() => new($"Broken probe at {privatePath}",
            new IOException("Untrusted readiness inner diagnostic"));

        var transport = new StorageRequestFailure(request => request.RequestUri?.Query.TrimEnd('=') == "?location",
            HttpStatusCode.InternalServerError, exception: _ => ProbeFailure());
        await using var provisioned = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(provisioned.Dependencies, configureServices: services =>
        {
            services.AddSingleton<HttpClientFactory>(transport);
            DiagnosticLogs.Capture(services, logs);
        });
        using var client = factory.CreateClient();
        await factory.Services.GetRequiredService<PlatformReadiness>().WhenReadyAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
        transport.FailRequests();
        using var failed = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Null(failed.Headers.RetryAfter);
        Assert.Contains(logs.Entries, entry => entry.Contains(safeFailure, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(privatePath, StringComparison.Ordinal)
            || entry.Contains("Untrusted readiness inner diagnostic", StringComparison.Ordinal));

        transport.RestoreRequests();
        using var recovered = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);

        using var hostLogs = DiagnosticLogs.Create();
        var builder = Host.CreateApplicationBuilder();
        DiagnosticLogs.Capture(builder.Services, hostLogs);
        builder.Services.AddSingleton<IReadinessProbe>(new PostgresProbe(() => { })
        {
            CheckObjectStore = () => throw ProbeFailure(),
        });
        builder.Services.AddSingleton<PlatformReadiness>();
        builder.Services.AddSingleton<ReadinessGate>();
        builder.Services.AddHostedService<ReadinessWatcher>();
        using var host = builder.Build();
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => stopping.TrySetResult());
        await host.StartAsync(ct);
        await stopping.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        await host.StopAsync(ct);
        Assert.Contains(hostLogs.Entries, entry => entry.Contains("BackgroundService failed", StringComparison.Ordinal)
            && entry.Contains(safeFailure, StringComparison.Ordinal));
        Assert.DoesNotContain(hostLogs.Entries, entry => entry.Contains(privatePath, StringComparison.Ordinal)
            || entry.Contains("Untrusted readiness inner diagnostic", StringComparison.Ordinal));
    }

    private static ObjectStore ProbeStorage(PlatformFactory factory, HttpClientFactory transport) =>
        new(Options.Create(new ObjectStoreOptions
        {
            Endpoint = factory.Dependencies.ObjectStoreEndpoint,
            Bucket = factory.Dependencies.Bucket,
            AccessKey = RustFsFixture.AccessKey,
            SecretKey = RustFsFixture.SecretKey,
        }), factory.Time, transport);

    private sealed class ProbeTransport(Func<HttpResponseMessage> respond) : HttpClientFactory
    {
        public Func<HttpResponseMessage> Respond { get; set; } = respond;

        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new Handler(this));

        private sealed class Handler(ProbeTransport transport) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(transport.Respond());
        }
    }

    private sealed class PostgresProbe(Action check) : IReadinessProbe
    {
        public Action Check { get; set; } = check;
        public Func<bool> CheckObjectStore { get; init; } = () => true;
        public int ObjectStoreChecks { get; private set; }

        public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<long?>(MigrationRunner.LatestVersion);

        public Task<BootstrapState?> GetBootstrapStateAsync(CancellationToken cancellationToken)
        {
            Check();
            return Task.FromResult<BootstrapState?>(new(MigrationRunner.LatestVersion, null));
        }

        public Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken)
        {
            ObjectStoreChecks++;
            return Task.FromResult(CheckObjectStore());
        }
    }

    private sealed class ProbeLogger<T> : ILogger<T>
    {
        public List<(string Message, Exception? Error)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((formatter(state, exception), exception));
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

    private static async Task AssertNotReadyProblemAsync(
        HttpClient client, string path, HttpMethod? method = null, ResponseSchemaValidator? contract = null)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        if (contract is not null)
        {
            await contract.AssertMatchesAsync(response);
        }

        if (method == HttpMethod.Head)
        {
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
            return;
        }

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());
    }

    internal static async Task<(HttpStatusCode Status, (string Status, string? Check) Body)> GetReadyAsync(HttpClient client)
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.GetAsync("/health/ready", ct);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Headers.RetryAfter);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var body = json.RootElement;
        Assert.Equal(JsonValueKind.Object, body.ValueKind);
        var status = body.GetProperty("status");
        Assert.Equal(JsonValueKind.String, status.ValueKind);

        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Equal(2, body.GetPropertyCount());
            var check = body.GetProperty("check");
            Assert.Equal(JsonValueKind.String, check.ValueKind);
            return (response.StatusCode, (status.GetString()!, check.GetString()));
        }

        Assert.Equal(1, body.GetPropertyCount());
        return (response.StatusCode, (status.GetString()!, null));
    }
}
