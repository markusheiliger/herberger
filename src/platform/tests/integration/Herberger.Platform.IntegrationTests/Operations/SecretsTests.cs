using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Herberger.Platform.IntegrationTests.Operations;

/// <summary>
/// Secrets come only from files under the secrets directory. A missing secret stops <c>initialize</c> and the
/// Platform with a message naming it; no output ever contains a secret value (User Story 1 scenario 3).
/// These tests run the real Platform executable.
/// </summary>
public sealed class SecretsTests : IDisposable
{
    private const string PostgresPassword = "pg-Secret-Value-4711";
    private const string AccessKey = "s3-Access-Value-4711";
    private const string SecretKey = "s3-Secret-Value-4711";

    private readonly string _secrets = Directory.CreateTempSubdirectory("herberger-secrets-").FullName;

    [Fact]
    public async Task Initialize_without_a_required_secret_fails_naming_it()
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey));

        var run = await RunPlatformAsync("initialize");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("'configuration'", run.Output, StringComparison.Ordinal);
        Assert.Contains("s3_secret_key", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Fact]
    public async Task Platform_without_a_required_secret_does_not_start_and_names_it()
    {
        WriteSecrets(("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var run = await RunPlatformAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("postgres_password", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Fact]
    public async Task Failed_initialization_output_never_contains_secret_values()
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var run = await RunPlatformAsync("initialize");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("'migrations'", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Fact]
    public async Task Unreadable_required_secret_stops_both_process_modes()
    {
        WriteRequiredSecrets();
        var path = Path.Combine(_secrets, "s3_secret_key");
        File.Delete(path);
        Directory.CreateDirectory(path);

        await AssertStartupRejectedAsync("s3_secret_key");
    }

    [Fact]
    public async Task Unmounted_secrets_cannot_be_supplied_as_environment_variables_in_production()
    {
        WriteSecrets(("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));
        await AssertStartupRejectedAsync("postgres_password", new()
        {
            ["postgres_password"] = PostgresPassword,
            ["ConnectionStrings__herberger"] = $"Host=127.0.0.1;Port=1;Password={PostgresPassword}",
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://club.example.org/path")]
    [InlineData("https://club.example.org?query")]
    [InlineData("https://club.example.org#fragment")]
    [InlineData("https://user:password@club.example.org")]
    [InlineData("http://club.example.org")]
    public async Task Invalid_public_base_url_stops_both_process_modes(string url)
    {
        WriteRequiredSecrets();
        await AssertStartupRejectedAsync("PublicBaseUrl", new() { ["Herberger__PublicBaseUrl"] = url });
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task Blank_smtp_username_does_not_require_a_password(string username)
    {
        WriteRequiredSecrets();
        var run = await RunConfiguredPlatformAsync(new() { ["Herberger__Smtp__UserName"] = username }, "initialize");
        Assert.Contains("'migrations'", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("smtp_password", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nonblank_smtp_username_requires_a_password_in_both_modes()
    {
        WriteRequiredSecrets();
        await AssertStartupRejectedAsync("smtp_password", new() { ["Herberger__Smtp__UserName"] = "test-relay-user" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Initialize_logs_json_and_exports_all_signals_only_when_configured(bool export)
    {
        WriteRequiredSecrets();
        var cancellation = TestContext.Current.CancellationToken;
        var received = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        await using var collector = CreateCollector(received);
        await collector.StartAsync(cancellation);
        var run = await RunConfiguredPlatformAsync(TelemetryEnvironment(export ? collector.Urls.Single() : null), "initialize");

        Assert.Contains("'migrations'", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
        var entries = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(entries);
        Assert.All(entries, line =>
        {
            using var entry = JsonDocument.Parse(line);
            Assert.True(entry.RootElement.TryGetProperty("message", out _));
        });
        AssertSignals(received, export);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Serving_process_redacts_token_paths_and_exports_all_signals_only_when_configured(bool export)
    {
        const string invitation = "invitation-fixture-private-value";
        const string recovery = "recovery-fixture-private-value";
        WriteRequiredSecrets();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var cancellation = timeout.Token;
        var received = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        await using var collector = CreateCollector(received);
        await collector.StartAsync(cancellation);
        var environment = TelemetryEnvironment(export ? collector.Urls.Single() : null);
        environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        environment["DOTNET_ENVIRONMENT"] = "Testing";
        environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        environment["Herberger__Bootstrap__Directory"] = _secrets;
        using var process = Process.Start(StartInfo(environment, []))!;
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            const string listening = "Now listening on: ";
            string message;
            do
            {
                message = await ReadMessageAsync();
            }
            while (!message.StartsWith(listening, StringComparison.Ordinal));

            using var client = new HttpClient { BaseAddress = new Uri(message[listening.Length..]) };
            foreach (var path in new[] { $"/invitations/{invitation}", $"/recovery/{recovery}" })
            {
                using var response = await client.GetAsync(path, cancellation);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }

            do
            {
                message = await ReadMessageAsync();
            }
            while (!message.Contains("/recovery/***", StringComparison.Ordinal));

            while (export && received.Count < 3)
            {
                await Task.Delay(20, cancellation);
            }

            AssertSignals(received, export);
            foreach (var payload in received.Values)
            {
                AssertNoCredentials(Encoding.UTF8.GetString(payload));
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            }
        }

        async Task<string> ReadMessageAsync()
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellation);
            if (line is null)
            {
                Assert.Fail($"The Platform stopped before the test request was logged: {await stderr.WaitAsync(cancellation)}");
            }

            AssertNoCredentials(line);
            using var entry = JsonDocument.Parse(line);
            return entry.RootElement.GetProperty("message").GetString()!;
        }

        static void AssertNoCredentials(string text)
        {
            AssertNoSecretValues(text);
            Assert.DoesNotContain(invitation, text, StringComparison.Ordinal);
            Assert.DoesNotContain(recovery, text, StringComparison.Ordinal);
        }
    }

    public void Dispose() => Directory.Delete(_secrets, recursive: true);

    private async Task AssertStartupRejectedAsync(string setting, Dictionary<string, string?>? environment = null)
    {
        foreach (var args in new[] { Array.Empty<string>(), ["initialize"] })
        {
            var run = await RunConfiguredPlatformAsync(environment, args);
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(setting, run.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("The Platform is ready", run.Output, StringComparison.Ordinal);
            AssertNoSecretValues(run.Output);
        }
    }

    private void WriteRequiredSecrets() =>
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

    private void WriteSecrets(params (string Name, string Value)[] secrets)
    {
        foreach (var (name, value) in secrets)
        {
            File.WriteAllText(Path.Combine(_secrets, name), value);
        }
    }

    private static void AssertNoSecretValues(string output)
    {
        foreach (var value in new[] { PostgresPassword, AccessKey, SecretKey })
        {
            Assert.DoesNotContain(value, output, StringComparison.Ordinal);
        }
    }

    private Task<PlatformRun> RunPlatformAsync(params string[] args) => RunConfiguredPlatformAsync(null, args);

    private async Task<PlatformRun> RunConfiguredPlatformAsync(Dictionary<string, string?>? environment, params string[] args)
    {
        using var process = Process.Start(StartInfo(environment, args))!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }

        return new PlatformRun(process.ExitCode, await stdout, await stderr);
    }

    private ProcessStartInfo StartInfo(Dictionary<string, string?>? environment, string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(PlatformExecutable());
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["HERBERGER_SECRETS_DIR"] = _secrets;
        start.Environment["Herberger__PublicBaseUrl"] = "https://club.example.org";
        start.Environment["Herberger__Club__Name"] = "Test Club";
        start.Environment["Herberger__Club__FirstAdministratorEmail"] = "first.admin@example.org";
        start.Environment["Herberger__Database__Host"] = "127.0.0.1";
        start.Environment["Herberger__Database__Port"] = "1";
        start.Environment["Herberger__ObjectStore__Endpoint"] = "http://127.0.0.1:1";
        start.Environment["Herberger__Smtp__Host"] = "127.0.0.1";
        start.Environment["Herberger__Smtp__From"] = "platform@example.org";
        start.Environment["Herberger__ReverseProxy__Trusted"] = "true";
        start.Environment["Herberger__ReverseProxy__TrustedPeer"] = "127.0.0.1";
        start.Environment["Herberger__Email__DispatcherEnabled"] = "false";
        start.Environment.Remove("OTEL_EXPORTER_OTLP_ENDPOINT");
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                if (value is null)
                {
                    start.Environment.Remove(name);
                }
                else
                {
                    start.Environment[name] = value;
                }
            }
        }

        return start;
    }

    private static WebApplication CreateCollector(ConcurrentDictionary<string, byte[]> received)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var collector = builder.Build();
        collector.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
        {
            using var payload = new MemoryStream();
            await request.Body.CopyToAsync(payload, request.HttpContext.RequestAborted);
            received[signal] = payload.ToArray();
            return Results.Bytes([], "application/x-protobuf");
        });
        return collector;
    }

    private static Dictionary<string, string?> TelemetryEnvironment(string? endpoint) => new()
    {
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint,
        ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
        ["OTEL_BSP_SCHEDULE_DELAY"] = "100",
        ["OTEL_BLRP_SCHEDULE_DELAY"] = "100",
        ["OTEL_METRIC_EXPORT_INTERVAL"] = "100",
    };

    private static void AssertSignals(ConcurrentDictionary<string, byte[]> received, bool export)
    {
        if (export)
        {
            Assert.Equal(new[] { "logs", "metrics", "traces" }, received.Keys.Order(StringComparer.Ordinal));
            Assert.All(received.Values, payload => Assert.NotEmpty(payload));
        }
        else
        {
            Assert.Empty(received);
        }
    }

    /// <summary>The Platform built next to this test run, in the same configuration.</summary>
    private static string PlatformExecutable()
    {
        var configuration = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;
        var path = Path.Combine(
            RepositoryPaths.Root, "src", "platform", "src", "Herberger.Platform.Api", "bin", configuration, "net10.0", "Herberger.Platform.Api.dll");
        Assert.True(File.Exists(path), $"Build the Platform first: {path} is missing.");
        return path;
    }

    private sealed record PlatformRun(int ExitCode, string StandardOutput, string StandardError)
    {
        public string Output => StandardOutput + StandardError;
    }
}
