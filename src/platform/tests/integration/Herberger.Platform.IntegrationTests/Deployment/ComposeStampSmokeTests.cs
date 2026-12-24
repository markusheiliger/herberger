using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    [Fact]
    public async Task Base_stamp_waits_for_initialization_and_requires_the_smtp_secret()
    {
        var directory = Directory.CreateTempSubdirectory("herberger-compose-");
        var project = $"herberger-smoke-{Guid.NewGuid():N}";
        var cancellationToken = TestContext.Current.CancellationToken;
        var secrets = directory.CreateSubdirectory("secrets").FullName;
        File.Copy(Path.Combine(RepositoryPaths.Root, "src/platform/deploy/workload/compose.yaml"),
            Path.Combine(directory.FullName, "compose.yaml"));
        File.WriteAllText(Path.Combine(directory.FullName, "operator.env"), $"""
            HERBERGER_PLATFORM_IMAGE={Environment.GetEnvironmentVariable("HERBERGER_SMOKE_IMAGE") ?? "herberger-platform:ci"}
            HERBERGER_PUBLIC_BASE_URL=https://localhost
            HERBERGER_HTTPS_PORT=127.0.0.1:0
            HERBERGER_CLUB_NAME=Compose Smoke Club
            HERBERGER_FIRST_ADMINISTRATOR_EMAIL=admin@example.test
            HERBERGER_SMTP_HOST=127.0.0.1
            HERBERGER_SMTP_USERNAME=platform@example.test
            HERBERGER_SMTP_FROM=platform@example.test
            """);
        foreach (var name in new[] { "postgres_password", "s3_access_key", "s3_secret_key", "smtp_password", "tls_certificate_password" })
        {
            File.WriteAllText(Path.Combine(secrets, name), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        File.WriteAllBytes(Path.Combine(secrets, "tls_certificate"),
            certificate.Export(X509ContentType.Pkcs12, File.ReadAllText(Path.Combine(secrets, "tls_certificate_password"))));

        try
        {
            var services = await ComposeAsync(cancellationToken, "config", "--services");
            Assert.Equal(new[] { "init", "platform", "postgres", "rustfs" },
                services.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal));

            var up = await Compose(cancellationToken, "up", "--detach", "--no-build", "--wait", "--wait-timeout", "180");
            if (up.ExitCode != 0)
            {
                var logs = await Compose(cancellationToken, "logs", "--no-color", "--tail", "30");
                Assert.Fail($"{up.Output}\n{logs.Output}");
            }

            var init = await ContainerIdAsync("init");
            var platform = await ContainerIdAsync("platform");
            Assert.Equal("0", await InspectAsync(init, "{{.State.ExitCode}}"));
            Assert.Equal("healthy", await InspectAsync(platform, "{{.State.Health.Status}}"));
            var finished = DateTimeOffset.Parse(await InspectAsync(init, "{{.State.FinishedAt}}"), CultureInfo.InvariantCulture);
            var started = DateTimeOffset.Parse(await InspectAsync(platform, "{{.State.StartedAt}}"), CultureInfo.InvariantCulture);
            Assert.True(finished <= started, "The Platform started before initialization completed.");
            foreach (var service in new[] { "postgres", "rustfs" })
            {
                Assert.Equal("0", await InspectAsync(await ContainerIdAsync(service), "{{len .HostConfig.PortBindings}}"));
            }

            await ComposeAsync(cancellationToken, "rm", "--stop", "--force", "platform");
            File.Delete(Path.Combine(secrets, "smtp_password"));
            var missing = await Compose(cancellationToken, "up", "--no-build", "--wait", "--wait-timeout", "30", "platform");
            Assert.NotEqual(0, missing.ExitCode);
            Assert.Contains("smtp_password", missing.Output, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                await ComposeAsync(CancellationToken.None, "down", "--volumes", "--remove-orphans");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        Task<string> ContainerIdAsync(string service) => ComposeAsync(cancellationToken, "ps", "--all", "--quiet", service);

        async Task<string> InspectAsync(string container, string format) =>
            RequireSuccess(await RunDockerAsync(directory.FullName, ["inspect", "--format", format, container], cancellationToken));

        Task<(int ExitCode, string Output)> Compose(CancellationToken token, params string[] args) =>
            RunDockerAsync(directory.FullName, ["compose", "--project-name", project, "--env-file", "operator.env", .. args], token);

        async Task<string> ComposeAsync(CancellationToken token, params string[] args) =>
            RequireSuccess(await Compose(token, args));
    }

    private static string RequireSuccess((int ExitCode, string Output) result)
    {
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output.Trim();
    }

    private static async Task<(int ExitCode, string Output)> RunDockerAsync(
        string directory, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("docker")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var process = Process.Start(start)!;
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
        var error = await stderr;
        return (process.ExitCode, process.ExitCode == 0 ? output : $"{output}\n{error}");
    }
}
