using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Members;
using Microsoft.AspNetCore.Identity;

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
            using var client = CreateClient(address);
            var previous = await StartupIdAsync("result.json");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", cancellation)).StatusCode);

            var coach = Guid.NewGuid();
            var team = Guid.NewGuid();
            var match = Guid.NewGuid();
            var video = Guid.NewGuid();
            var manager = Guid.NewGuid();
            var managerSecret = "hm_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var managerHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(managerSecret)));
            var coachPassword = Guid.NewGuid().ToString("N");
            const string coachEmail = "coach@example.org";
            var member = Member.Invite(coachEmail, "Smoke Coach", false, null, TimeProvider.System).Value!;
            var passwordHash = new PasswordHasher<Member>().HashPassword(member, coachPassword);
            await SqlAsync($"""
                INSERT INTO app.member (id, email, display_name, status, password_hash, security_stamp, invited_at, activated_at)
                VALUES ('{coach}', '{coachEmail}', 'Smoke Coach', 'active', '{passwordHash}', '{Guid.NewGuid()}', now(), now());
                INSERT INTO app.team (id, name, created_at) VALUES ('{team}', 'Smoke Team', now());
                INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES ('{team}', '{coach}', now());
                INSERT INTO app.match (id, team_id, title, created_by, created_at)
                VALUES ('{match}', '{team}', 'Smoke Match', '{coach}', now());
                INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key, inspection_state, size_bytes, created_at)
                VALUES ('{video}', '{match}', '{coach}', 'match.mp4', 'fixture/source', 'fixture/playback', 'accepted', 8, now());
                INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
                SELECT '{manager}', 'Smoke Manager', 'manager@example.org', decode('{managerHash}', 'hex'), 'active', id, now()
                FROM app.member WHERE email = 'admin@example.org';
                """);

            using var coachClient = CreateClient(address);
            using var signIn = await coachClient.PostAsJsonAsync($"{ClientSession.Prefix}/auth/token",
                new { email = coachEmail, password = coachPassword }, cancellation);
            Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
            var accessToken = (await ManagementSession.JsonAsync(signIn)).GetProperty("accessToken").GetString();
            coachClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var managerSession = StaffSession.For(CreateClient(address), managerSecret);
            var completed = await RequestAnalysisAsync();
            var detectionBytes = Encoding.UTF8.GetBytes("""{"players":[]}""");
            byte[] overlayBytes = [0, 0, 0, 24, 102, 116, 121, 112];
            await ReportSuccessAsync(await ClaimAsync(completed, "detection"), "detection-results", detectionBytes);
            await ReportSuccessAsync(await ClaimAsync(completed, "render"), "overlay-video", overlayBytes);
            await WaitForAsync(async () => await SqlAsync($"SELECT stage FROM app.analysis WHERE id = '{completed}'") == "completed");
            var artifacts = await SqlAsync($"SELECT id FROM app.artifact WHERE analysis_id = '{completed}' ORDER BY kind");
            var artifactIds = artifacts.Split('\n');
            Assert.Equal(2, artifactIds.Length);

            var pending = await RequestAnalysisAsync();
            var pendingCredential = await ClaimAsync(pending, "detection");
            string CheckpointSql() => $"""
                SELECT w."InstanceId" FROM wfc."Workflow" w JOIN app.analysis a ON a.workflow_instance_id = w."InstanceId"::text
                WHERE a.id = '{pending}' AND w."Status" = 0 AND w."NextExecution" IS NULL
                """;
            string checkpoint = "";
            await WaitForAsync(async () => (checkpoint = await SqlAsync(CheckpointSql())).Length > 0);

            await ComposeAsync("pause", "init");
            HttpClient? restartedClient = null;
            try
            {
                await ComposeAsync("restart", "platform");
                address = await ComposeAsync("port", "platform", "8443");
                restartedClient = CreateClient(address);
                for (var i = 0; ; i++)
                {
                    try
                    {
                        using var response = await restartedClient.GetAsync("/health/ready", cancellation);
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
                Assert.Equal(checkpoint, await SqlAsync(CheckpointSql()));
                Assert.Equal("detecting", await SqlAsync($"SELECT stage FROM app.analysis WHERE id = '{pending}'"));
            }
            finally
            {
                restartedClient?.Dispose();
                await ComposeAsync("unpause", "init");
            }

            using var readyClient = CreateClient(address);
            await WaitForAsync(async () =>
            {
                using var response = await readyClient.GetAsync("/health/ready", cancellation);
                return response.StatusCode == HttpStatusCode.OK;
            });
            var recovery = Stopwatch.StartNew();
            Assert.Equal(await StartupIdAsync("request.json"), await StartupIdAsync("result.json"));
            Assert.Equal(checkpoint, await SqlAsync(CheckpointSql()));
            Assert.Equal("completed", await SqlAsync($"SELECT stage FROM app.analysis WHERE id = '{completed}'"));
            Assert.Equal(artifacts, await SqlAsync($"SELECT id FROM app.artifact WHERE analysis_id = '{completed}' ORDER BY kind"));
            await ReportSuccessAsync(pendingCredential, "detection-results", detectionBytes);
            await WaitForAsync(async () => await SqlAsync($"SELECT stage FROM app.analysis WHERE id = '{pending}'") == "rendering", recovery);

            using var restartedCoach = CreateClient(address);
            restartedCoach.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            for (var i = 0; i < artifactIds.Length; i++)
            {
                using var response = await restartedCoach.GetAsync($"{ClientSession.Prefix}/artifacts/{artifactIds[i]}", cancellation);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(i == 0 ? detectionBytes : overlayBytes, await response.Content.ReadAsByteArrayAsync(cancellation));
            }

            foreach (var path in new[] { "invitations", "recovery" })
            {
                var token = Guid.NewGuid().ToString("N");
                using var response = await readyClient.GetAsync($"/{path}/{token}", cancellation);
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

            HttpClient CreateClient(string endpoint) => new(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                    presented is not null && presented.RawData.AsSpan().SequenceEqual(certificate.RawData),
            })
            {
                BaseAddress = new Uri($"https://localhost:{endpoint[(endpoint.LastIndexOf(':') + 1)..]}"),
            };

            async Task<Guid> RequestAnalysisAsync()
            {
                using var response = await coachClient.PostAsync($"{ClientSession.Prefix}/videos/{video}/analyses", null, cancellation);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return (await ManagementSession.JsonAsync(response)).GetProperty("analysisId").GetGuid();
            }

            async Task<string> ClaimAsync(Guid analysis, string kind)
            {
                string jobId = "";
                await WaitForAsync(async () => (jobId = await SqlAsync(
                    $"SELECT id FROM app.job WHERE analysis_id = '{analysis}' AND kind = '{kind}'")).Length > 0);
                return (await managerSession.ClaimAsync(Guid.Parse(jobId))).Credential;
            }

            async Task ReportSuccessAsync(string credential, string kind, byte[] bytes)
            {
                using var job = StaffSession.For(CreateClient(address), credential);
                var uploadId = await job.UploadArtifactAsync(kind, bytes);
                using var response = await job.SendAsync(
                    HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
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

        Task<string> SqlAsync(string sql) =>
            ComposeAsync("exec", "-T", "postgres", "psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-U", "herberger", "-d", "herberger", "-c", sql);

        async Task WaitForAsync(Func<Task<bool>> condition, Stopwatch? timer = null)
        {
            timer ??= Stopwatch.StartNew();
            var limit = TimeSpan.FromSeconds(60);
            while (timer.Elapsed < limit)
            {
                if (await condition())
                {
                    Assert.True(timer.Elapsed < limit, "The stamp did not settle within 60 seconds.");
                    return;
                }

                await Task.Delay(250, cancellation);
            }

            Assert.Fail("The stamp did not settle within 60 seconds.");
        }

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
