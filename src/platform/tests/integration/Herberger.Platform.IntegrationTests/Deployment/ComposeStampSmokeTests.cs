using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stamp_requires_its_secrets_and_completed_initialization(bool withSmtpPassword)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var stamp = Directory.CreateTempSubdirectory("herberger-compose-");
        try
        {
            PrepareStamp(stamp.FullName, withSmtpPassword);
            var services = await ComposeAsync(stamp.FullName, cancellation, "config", "--services");
            AssertSucceeded(services);
            Assert.Equal(
                ["init", "platform", "postgres", "rustfs"],
                services.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order());

            if (withSmtpPassword)
            {
                AssertSucceeded(await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "-d", "platform"));
                await WaitForLiveAsync(stamp.FullName, cancellation);
                var gated = await ComposeAsync(stamp.FullName, cancellation, "exec", "-T", "platform", "curl",
                    "-ksS", "--max-time", "5", "--write-out", "\n%{http_code}", "https://localhost:8443/api/client/v1/teams");
                AssertSucceeded(gated);
                Assert.EndsWith("\n503", gated.Output, StringComparison.Ordinal);
                using var problem = JsonDocument.Parse(gated.Output[..gated.Output.LastIndexOf('\n')]);
                Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());
            }

            if (!withSmtpPassword)
            {
                var start = await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "platform");
                Assert.NotEqual(0, start.ExitCode);
                var logs = await ComposeAsync(stamp.FullName, cancellation, "logs", "--no-color", "platform", "init");
                Assert.Contains("smtp_password", start.Output + start.Error + logs.Output + logs.Error, StringComparison.Ordinal);
                return;
            }

            var failed = await ComposeAsync(stamp.FullName, cancellation, "run", "--rm", "--no-deps",
                "-e", "PGOPTIONS=-c default_transaction_read_only=on", "init");
            Assert.NotEqual(0, failed.ExitCode);
            Assert.Contains("Initialization failed at step 'migrations'", failed.Output + failed.Error, StringComparison.Ordinal);
            await AssertNotReadyAsync(stamp.FullName, "initialization-failed", "migrations", cancellation);

            await InitializeAndWaitAsync(stamp.FullName, cancellation);
            var ids = await ComposeAsync(stamp.FullName, cancellation, "ps", "--all", "--quiet");
            AssertSucceeded(ids);
            var inspect = await RunDockerAsync(
                stamp.FullName, ["inspect", .. ids.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], cancellation);
            AssertSucceeded(inspect);
            using var json = JsonDocument.Parse(inspect.Output);
            var containers = json.RootElement.EnumerateArray().ToDictionary(
                container => container.GetProperty("Config").GetProperty("Labels").GetProperty("com.docker.compose.service").GetString()!,
                StringComparer.Ordinal);
            var init = containers["init"].GetProperty("State");
            var platform = containers["platform"].GetProperty("State");
            Assert.Equal("exited", init.GetProperty("Status").GetString());
            Assert.Equal(0, init.GetProperty("ExitCode").GetInt32());
            Assert.Equal("healthy", platform.GetProperty("Health").GetProperty("Status").GetString());

            foreach (var service in new[] { "postgres", "rustfs" })
            {
                var ports = containers[service].GetProperty("NetworkSettings").GetProperty("Ports");
                Assert.True(ports.ValueKind == JsonValueKind.Null || ports.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Null));
            }

            AssertSucceeded(await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "--force-recreate", "--no-deps", "-d", "platform"));
            await AssertNotReadyAsync(stamp.FullName, "initializing", "bootstrap", cancellation);
            await InitializeAndWaitAsync(stamp.FullName, cancellation);
        }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                AssertSucceeded(await ComposeAsync(stamp.FullName, cleanup.Token, "down", "--volumes", "--remove-orphans"));
            }
            finally
            {
                stamp.Delete(recursive: true);
            }
        }
    }

    private static async Task InitializeAndWaitAsync(string directory, CancellationToken cancellation)
    {
        AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "-d", "init"));
        AssertSucceeded(await ComposeAsync(directory, cancellation, "wait", "init"));
        AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "platform"));
    }

    private static async Task AssertNotReadyAsync(string directory, string status, string check, CancellationToken cancellation)
    {
        await WaitForLiveAsync(directory, cancellation);
        var ready = await ComposeAsync(directory, cancellation, "exec", "-T", "platform", "curl",
            "-ksS", "--max-time", "5", "--write-out", "\n%{http_code}", "https://localhost:8443/health/ready");
        AssertSucceeded(ready);
        Assert.EndsWith("\n503", ready.Output, StringComparison.Ordinal);
        using var report = JsonDocument.Parse(ready.Output[..ready.Output.LastIndexOf('\n')]);
        Assert.Equal(status, report.RootElement.GetProperty("status").GetString());
        Assert.Equal(check, report.RootElement.GetProperty("check").GetString());

        var api = await ComposeAsync(directory, cancellation, "exec", "-T", "platform", "curl",
            "-ksS", "--max-time", "5", "--write-out", "\n%{http_code}", "https://localhost:8443/api/client/v1/teams");
        AssertSucceeded(api);
        Assert.EndsWith("\n503", api.Output, StringComparison.Ordinal);
        using var problem = JsonDocument.Parse(api.Output[..api.Output.LastIndexOf('\n')]);
        Assert.Equal("https://herberger.app/problems/not-ready", problem.RootElement.GetProperty("type").GetString());
    }

    private static async Task WaitForLiveAsync(string directory, CancellationToken cancellation) =>
        AssertSucceeded(await ComposeAsync(directory, cancellation, "exec", "-T", "platform", "curl",
            "-kfsS", "--retry", "10", "--retry-connrefused", "--retry-max-time", "30", "--max-time", "5", "https://localhost:8443/health/live"));

    private static void PrepareStamp(string directory, bool withSmtpPassword)
    {
        File.Copy(
            Path.Combine(RepositoryPaths.Root, "src", "platform", "deploy", "workload", "compose.yaml"),
            Path.Combine(directory, "compose.yaml"));
        File.WriteAllText(Path.Combine(directory, "operator.env"), """
            HERBERGER_PLATFORM_IMAGE=herberger-platform:ci
            HERBERGER_HTTPS_PORT=127.0.0.1:0
            HERBERGER_PUBLIC_BASE_URL=https://localhost
            HERBERGER_CLUB_NAME=Test Club
            HERBERGER_FIRST_ADMINISTRATOR_EMAIL=admin@example.org
            HERBERGER_SMTP_HOST=127.0.0.1
            HERBERGER_SMTP_USERNAME=test
            HERBERGER_SMTP_FROM=platform@example.org
            """);

        var secrets = Directory.CreateDirectory(Path.Combine(directory, "secrets")).FullName;
        const string certificatePassword = "test-certificate";
        File.WriteAllText(Path.Combine(secrets, "postgres_password"), "test-postgres");
        File.WriteAllText(Path.Combine(secrets, "s3_access_key"), "test-s3-access");
        File.WriteAllText(Path.Combine(secrets, "s3_secret_key"), "test-s3-secret");
        File.WriteAllText(Path.Combine(secrets, "tls_certificate_password"), certificatePassword);
        if (withSmtpPassword)
        {
            File.WriteAllText(Path.Combine(secrets, "smtp_password"), "test-smtp");
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(Path.Combine(secrets, "tls_certificate"), certificate.Export(X509ContentType.Pkcs12, certificatePassword));
    }

    private static Task<CommandResult> ComposeAsync(string directory, CancellationToken cancellation, params string[] args) =>
        RunDockerAsync(directory, ["compose", "--project-name", Path.GetFileName(directory).ToLowerInvariant(), "--env-file", "operator.env", .. args], cancellation);

    private static async Task<CommandResult> RunDockerAsync(string directory, string[] args, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo("docker")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Docker did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation);
        }
        catch (OperationCanceledException) when (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new(process.ExitCode, await stdout, await stderr);
    }

    private static void AssertSucceeded(CommandResult result) =>
        Assert.True(result.ExitCode == 0, $"Docker exited with {result.ExitCode}:{Environment.NewLine}{result.Output}{result.Error}");

    private sealed record CommandResult(int ExitCode, string Output, string Error);
}
