using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    private static readonly string _workload = Path.Combine(RepositoryPaths.Root, "src", "platform", "deploy", "workload");

    [Fact]
    public async Task Only_current_initialization_opens_the_four_service_stamp()
    {
        await using var stamp = new Stamp();
        var config = await stamp.ComposeAsync("config", "--format", "json");
        using var document = JsonDocument.Parse(config);
        var services = document.RootElement.GetProperty("services");
        Assert.Equal(new[] { "init", "platform", "postgres", "rustfs" }, services.EnumerateObject().Select(service => service.Name).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "postgres", "rustfs" })
        {
            Assert.False(services.GetProperty(name).TryGetProperty("ports", out _));
        }

        await stamp.ComposeAsync("up", "--detach", "--no-build", "--wait", "--wait-timeout", "90");
        var first = await stamp.StartupIdAsync();
        await stamp.AssertSuccessfulResultAsync(first);

        // Prevent a fast reinitialization from hiding a stale result being accepted.
        await stamp.ComposeAsync("stop", "init");
        await stamp.ComposeAsync("restart", "platform");
        var probe = await stamp.ComposeAsync("exec", "-T", "platform", "curl", "-ksS", "--retry", "4", "--retry-delay", "1", "--retry-connrefused",
            "-w", "\n%{http_code}", "https://localhost:8443/health/ready");
        Assert.EndsWith("\n503", probe, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"initializing\"", probe, StringComparison.Ordinal);
        var second = await stamp.StartupIdAsync();
        Assert.NotEqual(first, second);

        await stamp.ComposeAsync("start", "init");
        await stamp.ComposeAsync("start", "--wait", "--wait-timeout", "90", "platform");
        await stamp.AssertSuccessfulResultAsync(second);
    }

    [Fact]
    public async Task Authenticated_smtp_override_requires_the_password_file()
    {
        await using var stamp = new Stamp(authenticatedSmtp: true);
        var result = await stamp.RunAsync("up", "--detach", "--no-build", "--wait", "--wait-timeout", "45");
        Assert.NotEqual(0, result.ExitCode);
        var logs = await stamp.RunAsync("logs", "--no-color", "platform", "init");
        Assert.Contains("smtp_password", result.Output + logs.Output, StringComparison.Ordinal);
    }

    private sealed class Stamp : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("herberger-compose-");
        private readonly string _project = $"herberger-test-{Guid.NewGuid():N}";
        private readonly bool _authenticatedSmtp;

        public Stamp(bool authenticatedSmtp = false)
        {
            _authenticatedSmtp = authenticatedSmtp;
            var secrets = _directory.CreateSubdirectory("secrets");
            var certPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            using var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
            File.WriteAllBytes(Path.Combine(secrets.FullName, "tls_certificate"), cert.Export(X509ContentType.Pfx, certPassword));
            File.WriteAllText(Path.Combine(secrets.FullName, "tls_certificate_password"), certPassword);
            foreach (var name in new[] { "postgres_password", "s3_access_key", "s3_secret_key" })
            {
                File.WriteAllText(Path.Combine(secrets.FullName, name), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            }

            var image = Environment.GetEnvironmentVariable("HERBERGER_TEST_PLATFORM_IMAGE") ?? "herberger-platform:ci";
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            File.WriteAllText(Path.Combine(_directory.FullName, "operator.env"), $"""
                HERBERGER_PLATFORM_IMAGE={image}
                HERBERGER_RUSTFS_IMAGE=rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620
                HERBERGER_HTTPS_PORT={((IPEndPoint)listener.LocalEndpoint).Port}
                HERBERGER_PUBLIC_BASE_URL=https://localhost
                HERBERGER_CLUB_NAME=Smoke Test Club
                HERBERGER_FIRST_ADMINISTRATOR_EMAIL=first.admin@example.org
                HERBERGER_SMTP_HOST=localhost
                HERBERGER_SMTP_FROM=platform@example.org
                HERBERGER_SMTP_USERNAME={(authenticatedSmtp ? "relay-user" : "")}
                """);
        }

        public async Task<string> StartupIdAsync() =>
            (await ComposeAsync("exec", "-T", "platform", "cat", "/var/lib/herberger/bootstrap/startup-id")).Trim();

        public async Task AssertSuccessfulResultAsync(string id)
        {
            var marker = await ComposeAsync("exec", "-T", "platform", "cat", "/var/lib/herberger/bootstrap/result.json");
            using var json = JsonDocument.Parse(marker);
            Assert.Equal(id, json.RootElement.GetProperty("startup_id").GetString());
            Assert.Equal("succeeded", json.RootElement.GetProperty("state").GetString());
        }

        public async Task<string> ComposeAsync(params string[] args)
        {
            var result = await RunAsync(args);
            Assert.True(result.ExitCode == 0, $"docker compose {string.Join(' ', args)} exited {result.ExitCode}:\n{result.Output}");
            return result.Output;
        }

        public async Task<(int ExitCode, string Output)> RunAsync(params string[] args) =>
            await RunCoreAsync(_authenticatedSmtp, args, TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            try
            {
                var result = await RunCoreAsync(false, ["down", "--volumes", "--remove-orphans", "--timeout", "5"], CancellationToken.None);
                Assert.True(result.ExitCode == 0, result.Output);
            }
            finally
            {
                _directory.Delete(recursive: true);
            }
        }

        private async Task<(int ExitCode, string Output)> RunCoreAsync(bool smtpOverride, string[] args, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[]
            {
                "compose", "--project-name", _project, "--project-directory", _directory.FullName, "--env-file",
                Path.Combine(_directory.FullName, "operator.env"), "-f", Path.Combine(_workload, "compose.yaml"),
            }.Concat(smtpOverride ? ["-f", Path.Combine(_workload, "compose.smtp-auth.yaml")] : Array.Empty<string>()).Concat(args))
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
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

            var output = await stdout;
            var errors = await stderr;
            return (process.ExitCode, process.ExitCode == 0 ? output : output + errors);
        }
    }
}
