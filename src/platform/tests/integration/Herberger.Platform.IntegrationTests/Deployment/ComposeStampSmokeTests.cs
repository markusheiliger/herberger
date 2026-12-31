using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.IntegrationTests.Processing;
using Microsoft.AspNetCore.Identity;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    private static readonly string _workload = Path.Combine(RepositoryPaths.Root, "src", "platform", "deploy", "workload");
    private static readonly byte[] _detections = Encoding.UTF8.GetBytes("""{"players":[]}""");
    private static readonly byte[] _overlay = [0, 0, 0, 24, 102, 116, 121, 112];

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
    public async Task A_claimed_workflow_resumes_after_the_stamp_reinitializes()
    {
        await using var stamp = new Stamp();
        await stamp.ComposeAsync("up", "--detach", "--no-build", "--wait", "--wait-timeout", "90");
        var first = await stamp.StartupIdAsync();
        await stamp.AssertSuccessfulResultAsync(first);
        var (coach, videoId, secret) = await SeedWorkflowInputsAsync(stamp);
        using var coachClient = stamp.CreateClient();
        using var client = await ClientSession.SignInAsync(coachClient, coach);
        using var manager = StaffSession.For(stamp.CreateClient(), secret);

        var completed = await RequestAsync(client, videoId);
        var detection = await WaitForJobAsync(stamp, completed, "detection");
        var (_, detectionCredential) = await manager.ClaimAsync(detection);
        await FinishAsync(stamp, detectionCredential, "detection-results", _detections);
        var render = await WaitForJobAsync(stamp, completed, "render");
        var (_, renderCredential) = await manager.ClaimAsync(render);
        await FinishAsync(stamp, renderCredential, "overlay-video", _overlay);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(stamp, completed) == "completed");
        var detectionId = await ArtifactIdAsync(stamp, completed, "detection-results");
        var overlayId = await ArtifactIdAsync(stamp, completed, "overlay-video");

        var pending = await RequestAsync(client, videoId);
        var jobId = await WaitForJobAsync(stamp, pending, "detection");
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        string checkpoint = "";
        await AnalysisDriver.WaitForAsync(async () => (checkpoint = await CheckpointAsync(stamp, pending, jobId)).Length > 0);

        await stamp.ComposeAsync("stop", "init");
        await stamp.ComposeAsync("restart", "platform");
        var probe = await stamp.ComposeAsync("exec", "-T", "platform", "curl", "-ksS", "--retry", "4", "--retry-delay", "1", "--retry-connrefused",
            "-w", "\n%{http_code}", "https://localhost:8443/health/ready");
        Assert.EndsWith("\n503", probe, StringComparison.Ordinal);
        var second = await stamp.StartupIdAsync();
        Assert.NotEqual(first, second);
        await stamp.AssertSuccessfulResultAsync(first);
        Assert.Equal(checkpoint, await CheckpointAsync(stamp, pending, jobId));
        Assert.Equal("claimed", await stamp.SqlAsync($"SELECT state FROM app.job WHERE id = '{jobId}'"));
        Assert.Equal("", await stamp.SqlAsync($"SELECT result FROM app.job_attempt WHERE id = '{attemptId}'"));

        await stamp.ComposeAsync("start", "init");
        using var probeClient = stamp.CreateClient();
        await AnalysisDriver.WaitForAsync(async () =>
        {
            using var response = await probeClient.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            return response.StatusCode == HttpStatusCode.OK;
        });
        var clock = Stopwatch.StartNew();
        await stamp.AssertSuccessfulResultAsync(second);
        Assert.Equal(checkpoint, await CheckpointAsync(stamp, pending, jobId));
        Assert.Equal("completed", await StageAsync(stamp, completed));
        Assert.Equal(detectionId, await ArtifactIdAsync(stamp, completed, "detection-results"));
        Assert.Equal(overlayId, await ArtifactIdAsync(stamp, completed, "overlay-video"));
        using var detectionResult = await client.GetAsync($"/artifacts/{detectionId}");
        Assert.Equal(HttpStatusCode.OK, detectionResult.StatusCode);
        Assert.Equal(_detections, await detectionResult.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        using var overlayResult = await client.GetAsync($"/artifacts/{overlayId}");
        Assert.Equal(HttpStatusCode.OK, overlayResult.StatusCode);
        Assert.Equal(_overlay, await overlayResult.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        await FinishAsync(stamp, credential, "detection-results", _detections);
        await AnalysisDriver.WaitForAsync(async () => await StageAsync(stamp, pending) == "rendering");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"The workflow resumed after {clock.Elapsed}.");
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

    private static async Task<(SeededMember Coach, Guid VideoId, string ManagerSecret)> SeedWorkflowInputsAsync(Stamp stamp)
    {
        var member = Member.Invite("coach@example.org", "Restart Coach", false, null, TimeProvider.System).Value!;
        var password = ManagementSession.DefaultPassword;
        var passwordHash = new PasswordHasher<Member>().HashPassword(member, password);
        var teamId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        var videoId = Guid.NewGuid();
        var (secret, hash) = StaffCredentials.NewManagerSecret();
        await stamp.SqlAsync($"""
            INSERT INTO app.member (id, email, display_name, status, password_hash, security_stamp, invited_at, activated_at)
                VALUES ('{member.Id}', '{member.Email}', '{member.DisplayName}', 'active', '{passwordHash}', '{Guid.NewGuid():N}', now(), now());
            INSERT INTO app.team (id, name, created_at) VALUES ('{teamId}', 'Restart Team', now());
            INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES ('{teamId}', '{member.Id}', now());
            INSERT INTO app.match (id, team_id, title, created_by, created_at) VALUES ('{matchId}', '{teamId}', 'Restart Match', '{member.Id}', now());
            INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key, inspection_state, size_bytes, created_at)
                VALUES ('{videoId}', '{matchId}', '{member.Id}', 'game.mp4', 'unused-source', 'unused-playback', 'accepted', 1, now());
            INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
                SELECT '{Guid.NewGuid()}', 'Restart Manager', 'manager@example.org', decode('{Convert.ToHexString(hash)}', 'hex'), 'active', id, now()
                FROM app.member WHERE is_administrator;
            """);
        return (new SeededMember(member.Id, member.Email, member.DisplayName, password), videoId, secret);
    }

    private static async Task<Guid> RequestAsync(ClientSession client, Guid videoId)
    {
        using var response = await client.SendAsync(HttpMethod.Post, $"/videos/{videoId}/analyses");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await ManagementSession.JsonAsync(response)).GetProperty("analysisId").GetGuid();
    }

    private static async Task<Guid> WaitForJobAsync(Stamp stamp, Guid analysisId, string kind)
    {
        Guid id = default;
        await AnalysisDriver.WaitForAsync(async () => Guid.TryParse(
            await stamp.SqlAsync($"SELECT id FROM app.job WHERE analysis_id = '{analysisId}' AND kind = '{kind}'"), out id));
        return id;
    }

    private static async Task FinishAsync(Stamp stamp, string credential, string kind, byte[] result)
    {
        using var job = StaffSession.For(stamp.CreateClient(), credential);
        var uploadId = await job.UploadArtifactAsync(kind, result);
        using var response = await job.SendAsync(
            HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = new[] { uploadId } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<string> StageAsync(Stamp stamp, Guid analysisId) =>
        stamp.SqlAsync($"SELECT stage FROM app.analysis WHERE id = '{analysisId}'");

    private static Task<string> ArtifactIdAsync(Stamp stamp, Guid analysisId, string kind) =>
        stamp.SqlAsync($"SELECT id FROM app.artifact WHERE analysis_id = '{analysisId}' AND kind = '{kind}' AND deleted_at IS NULL");

    private static Task<string> CheckpointAsync(Stamp stamp, Guid analysisId, Guid jobId) =>
        stamp.SqlAsync($"""
            SELECT w."InstanceId" FROM app.analysis a
            JOIN wfc."Workflow" w ON w."InstanceId"::text = a.workflow_instance_id
            JOIN wfc."Subscription" s ON s."WorkflowId" = a.workflow_instance_id
            WHERE a.id = '{analysisId}' AND s."EventName" = 'job-attempt-ended' AND s."EventKey" = '{jobId:N}';
            """);

    private sealed class Stamp : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("herberger-compose-");
        private readonly string _project = $"herberger-test-{Guid.NewGuid():N}";
        private readonly bool _authenticatedSmtp;
        private readonly string _thumbprint;
        private readonly int _port;

        public Stamp(bool authenticatedSmtp = false)
        {
            _authenticatedSmtp = authenticatedSmtp;
            var secrets = _directory.CreateSubdirectory("secrets");
            var certPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var now = DateTimeOffset.UtcNow;
            using var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
            _thumbprint = cert.Thumbprint;
            File.WriteAllBytes(Path.Combine(secrets.FullName, "tls_certificate"), cert.Export(X509ContentType.Pfx, certPassword));
            File.WriteAllText(Path.Combine(secrets.FullName, "tls_certificate_password"), certPassword);
            foreach (var name in new[] { "postgres_password", "s3_access_key", "s3_secret_key" })
            {
                File.WriteAllText(Path.Combine(secrets.FullName, name), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            }

            var image = Environment.GetEnvironmentVariable("HERBERGER_TEST_PLATFORM_IMAGE") ?? "herberger-platform:ci";
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            File.WriteAllText(Path.Combine(_directory.FullName, "operator.env"), $"""
                HERBERGER_PLATFORM_IMAGE={image}
                HERBERGER_RUSTFS_IMAGE=rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620
                HERBERGER_HTTPS_PORT={_port}
                HERBERGER_PUBLIC_BASE_URL=https://localhost
                HERBERGER_CLUB_NAME=Smoke Test Club
                HERBERGER_FIRST_ADMINISTRATOR_EMAIL=first.admin@example.org
                HERBERGER_SMTP_HOST=localhost
                HERBERGER_SMTP_FROM=platform@example.org
                HERBERGER_SMTP_USERNAME={(authenticatedSmtp ? "relay-user" : "")}
                """);
        }

        public HttpClient CreateClient() => new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate?.Thumbprint == _thumbprint,
        })
        {
            BaseAddress = new Uri($"https://localhost:{_port}"),
        };

        public async Task<string> SqlAsync(string sql) =>
            (await ComposeAsync("exec", "-T", "postgres", "psql", "-XAtq", "-v", "ON_ERROR_STOP=1", "-U", "herberger", "-d", "herberger", "-c", sql)).Trim();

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
