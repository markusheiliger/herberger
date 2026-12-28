using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    [Fact]
    public async Task Stamp_waits_for_current_startup_and_does_not_publish_storage()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var name = $"smoke-{Guid.NewGuid():N}";
        var directory = Directory.CreateTempSubdirectory("herberger-compose-");
        var workload = Path.Combine(RepositoryPaths.Root, "src/platform/deploy/workload");
        try
        {
            File.Copy(Path.Combine(workload, "compose.yaml"), Path.Combine(directory.FullName, "compose.yaml"));
            var secrets = Directory.CreateDirectory(Path.Combine(directory.FullName, "secrets"));
            var password = Guid.NewGuid().ToString("N");
            foreach (var secret in new[] { "postgres_password", "s3_access_key", "s3_secret_key", "tls_certificate_password" })
            {
                File.WriteAllText(Path.Combine(secrets.FullName, secret), password);
            }

            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(Path.Combine(secrets.FullName, "tls_certificate"), certificate.Export(X509ContentType.Pfx, password));
            var envPath = Path.Combine(directory.FullName, "operator.env");
            File.WriteAllText(envPath, $"""
                HERBERGER_STAMP={name}
                HERBERGER_PLATFORM_IMAGE=herberger-platform:{name}
                HERBERGER_PUBLIC_BASE_URL=https://localhost
                HERBERGER_HTTPS_PORT=0
                HERBERGER_CLUB_NAME=Smoke Club
                HERBERGER_FIRST_ADMINISTRATOR_EMAIL=admin@example.org
                HERBERGER_SMTP_HOST=localhost
                HERBERGER_SMTP_FROM=platform@example.org
                HERBERGER_SMTP_USERNAME=
                """);

            await SucceedsAsync(cancellation, "build", "--quiet", "-t", $"herberger-platform:{name}",
                "-f", "src/platform/src/Herberger.Platform.Api/Dockerfile", ".");
            var services = await ComposeAsync("config", "--services");
            Assert.Equal(new[] { "init", "platform", "postgres", "rustfs" }, services.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
            await ComposeAsync("up", "-d", "--no-build", "--wait", "--wait-timeout", "180");
            foreach (var service in new[] { "postgres", "rustfs" })
            {
                var container = await ComposeAsync("ps", "-q", service);
                Assert.Contains(
                    await SucceedsAsync(cancellation, "inspect", "--format", "{{json .HostConfig.PortBindings}}", container),
                    new[] { "{}", "null" });
            }

            var address = await ComposeAsync("port", "platform", "8443");
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                    presented is not null && presented.RawData.AsSpan().SequenceEqual(certificate.RawData),
            };
            using var client = new HttpClient(handler);
            static Uri ReadyUrl(string endpoint) => new($"https://localhost:{endpoint[(endpoint.LastIndexOf(':') + 1)..]}/health/ready");
            var previous = await StartupIdAsync("result.json");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ReadyUrl(address), cancellation)).StatusCode);

            await ComposeAsync("pause", "init");
            try
            {
                await ComposeAsync("restart", "platform");
                address = await ComposeAsync("port", "platform", "8443");
                for (var i = 0; ; i++)
                {
                    try
                    {
                        using var response = await client.GetAsync(ReadyUrl(address), cancellation);
                        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                        break;
                    }
                    catch (HttpRequestException) when (i < 40)
                    {
                        await Task.Delay(250, cancellation);
                    }
                }

                Assert.NotEqual(previous, await StartupIdAsync("request.json"));
                Assert.Equal(previous, await StartupIdAsync("result.json"));
            }
            finally
            {
                await ComposeAsync("unpause", "init");
            }

            await ComposeAsync("up", "-d", "--no-build", "--wait", "--wait-timeout", "180");
            Assert.Equal(await StartupIdAsync("request.json"), await StartupIdAsync("result.json"));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ReadyUrl(address), cancellation)).StatusCode);

            var origin = ReadyUrl(address);
            foreach (var path in new[] { "invitations", "recovery" })
            {
                var token = Guid.NewGuid().ToString("N");
                using var response = await client.GetAsync(new Uri(origin, $"/{path}/{token}"), cancellation);
                var logs = await ComposeAsync("logs", "--no-color", "init", "platform");
                Assert.DoesNotContain(token, logs, StringComparison.Ordinal);
                Assert.DoesNotContain(password, logs, StringComparison.Ordinal);
            }

            File.Copy(Path.Combine(workload, "compose.smtp-auth.yaml"), Path.Combine(directory.FullName, "compose.smtp-auth.yaml"));
            File.AppendAllText(envPath, "\nHERBERGER_SMTP_USERNAME=mailer\n");
            var missing = await DockerAsync(cancellation, "compose", "--env-file", envPath,
                "-f", Path.Combine(directory.FullName, "compose.yaml"),
                "-f", Path.Combine(directory.FullName, "compose.smtp-auth.yaml"), "up", "-d", "--no-build");
            Assert.NotEqual(0, missing.ExitCode);
            Assert.Contains("smtp_password", missing.Output, StringComparison.Ordinal);
        }
        finally
        {
            await DockerAsync(CancellationToken.None, "compose", "--env-file", Path.Combine(directory.FullName, "operator.env"),
                "-f", Path.Combine(directory.FullName, "compose.yaml"), "down", "--volumes", "--remove-orphans");
            await DockerAsync(CancellationToken.None, "image", "rm", $"herberger-platform:{name}");
            directory.Delete(recursive: true);
        }

        Task<string> ComposeAsync(params string[] args) =>
            SucceedsAsync(cancellation, ["compose", "--env-file", Path.Combine(directory.FullName, "operator.env"),
                "-f", Path.Combine(directory.FullName, "compose.yaml"), .. args]);

        async Task<string?> StartupIdAsync(string file)
        {
            var json = await ComposeAsync("exec", "-T", "platform", "cat", $"/var/lib/herberger/bootstrap/{file}");
            using var document = JsonDocument.Parse(json);
            if (file == "result.json")
            {
                Assert.Equal("succeeded", document.RootElement.GetProperty("state").GetString());
            }

            return document.RootElement.GetProperty("startup_id").GetString();
        }
    }

    private static async Task<string> SucceedsAsync(CancellationToken cancellation, params string[] args)
    {
        var result = await DockerAsync(cancellation, args);
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Stdout.Trim();
    }

    private static async Task<(int ExitCode, string Stdout, string Output)> DockerAsync(CancellationToken cancellation, params string[] args)
    {
        var start = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = RepositoryPaths.Root,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var output = await stdout;
        return (process.ExitCode, output, output + await stderr);
    }
}
