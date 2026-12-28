using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Deployment;

public sealed class ComposeStampSmokeTests
{
    private static readonly string _workload = Path.Combine(RepositoryPaths.Root, "src", "platform", "deploy", "workload");

    [Theory]
    [InlineData(null)]
    [InlineData("compose.caddy.yaml")]
    [InlineData("compose.reverse-proxy.yaml")]
    public async Task Deployment_mode_only_mounts_smtp_password_when_authentication_is_selected(string? mode)
    {
        var ct = TestContext.Current.CancellationToken;
        var stamp = Directory.CreateTempSubdirectory("herberger-smtp-compose-");
        try
        {
            PrepareStamp(stamp.FullName, withSmtpPassword: false);
            File.AppendAllText(Path.Combine(stamp.FullName, "operator.env"),
                "\nHERBERGER_SMTP_USERNAME=\nHERBERGER_PUBLIC_HOST=club.example.org\nHERBERGER_PROXY_TRUSTED_PEER=127.0.0.1\n");
            var files = new List<string> { "-f", "compose.yaml" };
            if (mode is not null)
            {
                File.Copy(Path.Combine(_workload, mode), Path.Combine(stamp.FullName, mode));
                files.AddRange(["-f", mode]);
            }

            var unauthenticated = await ComposeAsync(stamp.FullName, ct, [.. files, "config", "--format", "json"]);
            AssertSucceeded(unauthenticated);
            Assert.DoesNotContain("smtp_password", unauthenticated.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(stamp.FullName, "secrets", "smtp_password")));

            File.Copy(Path.Combine(_workload, "compose.smtp-auth.yaml"), Path.Combine(stamp.FullName, "compose.smtp-auth.yaml"));
            var authenticated = await ComposeAsync(stamp.FullName, ct,
                [.. files, "-f", "compose.smtp-auth.yaml", "config", "--format", "json"]);
            AssertSucceeded(authenticated);
            using var config = JsonDocument.Parse(authenticated.Output);
            Assert.Contains(config.RootElement.GetProperty("services").GetProperty("platform").GetProperty("secrets").EnumerateArray(),
                secret => secret.GetProperty("source").GetString() == "smtp_password");
        }
        finally
        {
            stamp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Populated_stamp_stays_not_ready_until_ordered_upgrade_succeeds_after_a_failure()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var stamp = Directory.CreateTempSubdirectory("herberger-upgrade-");
        var directory = stamp.FullName;
        try
        {
            PrepareStamp(directory, withSmtpPassword: true);
            File.WriteAllText(Path.Combine(directory, "compose.override.yaml"), """
                services:
                  postgres:
                    networks: [internal, egress]
                    ports: ["127.0.0.1::5432"]
                """);
            AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "postgres"));
            var binding = await ComposeAsync(directory, cancellation, "port", "postgres", "5432");
            AssertSucceeded(binding);
            var connection = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = IPEndPoint.Parse(binding.Output.Trim()).Port,
                Database = "herberger",
                Username = "herberger",
                Password = "test-postgres",
            };
            new MigrationRunner(connection.ConnectionString).MigrateUp(202612210014);

            var club = Guid.NewGuid();
            var member = Guid.NewGuid();
            var team = Guid.NewGuid();
            var deletion = Guid.NewGuid();
            await SqlAsync(directory, $"""
                INSERT INTO app.club (id, name, created_at) VALUES ('{club}', 'Existing Club', now());
                INSERT INTO app.member (id, email, display_name, is_administrator, status, security_stamp, invited_at)
                    VALUES ('{member}', 'admin@example.org', 'Existing Administrator', true, 'active', 'existing', now());
                INSERT INTO app.team (id, name, created_at) VALUES ('{team}', 'Existing Team', now());
                INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES ('{team}', '{member}', now());
                INSERT INTO app.media_deletion (id, total_objects, pending_keys) VALUES ('{deletion}', 1, ARRAY['existing-file']);
                CREATE TABLE app.email_retry (test_conflict boolean);
                """, cancellation);

            AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "-d", "platform"));
            await AssertNotReadyAsync(directory, "initializing", "bootstrap", cancellation);
            Assert.Equal("202612210014", await SchemaVersionAsync());

            AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "-d", "init"));
            await WaitUntilAsync(async ct =>
            {
                var logs = await ComposeAsync(directory, ct, "logs", "--no-color", "init");
                AssertSucceeded(logs);
                return (logs.Output + logs.Error).Contains("Initialization exited with code 1.", StringComparison.Ordinal);
            }, cancellation);
            await AssertNotReadyAsync(directory, "initialization-failed", "migrations", cancellation);
            Assert.Equal("202612210015", await SchemaVersionAsync());
            Assert.Equal("202612210015", await SqlAsync(directory, """
                SELECT "Version" FROM app."VersionInfo" WHERE "Version" > 202612210014 ORDER BY "Version";
                """, cancellation));
            Assert.Equal("existing-file", await SqlAsync(directory, $"""
                SELECT object_key FROM app.media_deletion_object WHERE deletion_id = '{deletion}' AND pending;
                """, cancellation));

            await SqlAsync(directory, "DROP TABLE app.email_retry;", cancellation);
            AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--force-recreate", "--no-deps", "-d", "init"));
            AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "platform"));
            var ready = await ReadinessAsync(directory, cancellation);
            AssertSucceeded(ready);
            Assert.EndsWith("\n200", ready.Output, StringComparison.Ordinal);
            Assert.Equal(MigrationRunner.LatestVersion.ToString(CultureInfo.InvariantCulture), await SchemaVersionAsync());
            Assert.Equal("Existing Club|Existing Team|Existing Administrator", await SqlAsync(directory, $"""
                SELECT c.name, t.name, m.display_name
                FROM app.club c CROSS JOIN app.team_assignment a
                JOIN app.team t ON t.id = a.team_id JOIN app.member m ON m.id = a.member_id
                WHERE c.id = '{club}' AND t.id = '{team}' AND m.id = '{member}';
                """, cancellation));
        }
        finally
        {
            await RemoveStampAsync(stamp);
        }

        Task<string> SchemaVersionAsync() => SqlAsync(directory, """SELECT max("Version") FROM app."VersionInfo";""", cancellation);
    }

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
            var config = await ComposeAsync(stamp.FullName, cancellation, "config", "--format", "json");
            AssertSucceeded(config);
            using var model = JsonDocument.Parse(config.Output);
            var services = model.RootElement.GetProperty("services");
            Assert.Equal(
                ["init", "platform", "postgres", "rustfs"],
                services.EnumerateObject().Select(service => service.Name).Order(StringComparer.Ordinal));
            foreach (var name in new[] { "postgres", "rustfs" })
            {
                FixtureImageTests.AssertPinned(Assert.IsType<string>(services.GetProperty(name).GetProperty("image").GetString()));
            }

            if (!withSmtpPassword)
            {
                var start = await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "platform");
                Assert.NotEqual(0, start.ExitCode);
                var logs = await ComposeAsync(stamp.FullName, cancellation, "logs", "--no-color", "platform", "init");
                Assert.Contains("smtp_password", start.Output + start.Error + logs.Output + logs.Error, StringComparison.Ordinal);
                return;
            }

            var fault = Path.Combine(stamp.FullName, "compose.override.yaml");
            File.WriteAllText(fault, """
                services:
                  init:
                    environment:
                      DOTNET_STARTUP_HOOKS: /test-missing-initialization-hook.dll
                """);
            AssertSucceeded(await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "-d", "init"));
            await WaitForLiveAsync(stamp.FullName, cancellation);
            await WaitUntilAsync(async ct =>
            {
                var ready = await ReadinessAsync(stamp.FullName, ct);
                AssertSucceeded(ready);
                return ready.Output.Contains("\"process-exit\"", StringComparison.Ordinal);
            }, cancellation);
            await AssertNotReadyAsync(stamp.FullName, "initialization-failed", "process-exit", cancellation);
            var uncategorized = await ComposeAsync(stamp.FullName, cancellation, "logs", "--no-color", "init");
            AssertSucceeded(uncategorized);
            Assert.Contains("Initialization exited with code ", uncategorized.Output + uncategorized.Error, StringComparison.Ordinal);
            var platformLogs = await ComposeAsync(stamp.FullName, cancellation, "logs", "--no-color", "platform");
            AssertSucceeded(platformLogs);
            Assert.DoesNotContain("malformed status", platformLogs.Output + platformLogs.Error, StringComparison.Ordinal);

            File.WriteAllText(fault, """
                services:
                  init:
                    environment:
                      PGOPTIONS: "-c default_transaction_read_only=on"
                """);
            AssertSucceeded(await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "--force-recreate", "--no-deps", "-d", "init"));
            await WaitUntilAsync(async ct =>
            {
                var logs = await ComposeAsync(stamp.FullName, ct, "logs", "--no-color", "init");
                AssertSucceeded(logs);
                return logs.Output.Contains("Initialization exited with code 1.", StringComparison.Ordinal);
            }, cancellation);
            var failed = await ComposeAsync(stamp.FullName, cancellation, "logs", "--no-color", "init");
            AssertSucceeded(failed);
            Assert.Contains("Initialization failed at step 'migrations'", failed.Output + failed.Error, StringComparison.Ordinal);
            await AssertNotReadyAsync(stamp.FullName, "initialization-failed", "migrations", cancellation);

            await VerifyInitializationExitAsync(stamp.FullName, fault, cancellation);
            AssertSucceeded(await ComposeAsync(stamp.FullName, cancellation, "up", "--no-build", "--wait", "--wait-timeout", "120", "platform"));
            var ids = await ComposeAsync(stamp.FullName, cancellation, "ps", "--all", "--quiet");
            AssertSucceeded(ids);
            var inspect = await RunDockerAsync(
                stamp.FullName, ["inspect", .. ids.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], cancellation);
            AssertSucceeded(inspect);
            using var json = JsonDocument.Parse(inspect.Output);
            var containers = json.RootElement.EnumerateArray().ToDictionary(
                container => container.GetProperty("Config").GetProperty("Labels").GetProperty("com.docker.compose.service").GetString()!,
                StringComparer.Ordinal);
            var platform = containers["platform"].GetProperty("State");
            Assert.Equal("healthy", platform.GetProperty("Health").GetProperty("Status").GetString());

            foreach (var service in new[] { "postgres", "rustfs" })
            {
                var ports = containers[service].GetProperty("NetworkSettings").GetProperty("Ports");
                Assert.True(ports.ValueKind == JsonValueKind.Null || ports.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Null));
            }

            static async Task VerifyInitializationExitAsync(string directory, string fault, CancellationToken cancellation)
            {
                var wrapper = Path.Combine(directory, "test-bin");
                Directory.CreateDirectory(wrapper);
                var dotnet = Path.Combine(wrapper, "dotnet");
                File.WriteAllText(dotnet, """
                    #!/bin/sh
                    set -eu
                    PATH="${PATH#*:}" dotnet "$@"
                    touch /tmp/steps-completed
                    while [ ! -s /tmp/exit-code ]; do sleep 0.1; done
                    code=$(cat /tmp/exit-code)
                    rm /tmp/steps-completed /tmp/exit-code
                    exit "$code"
                    """);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }

                File.WriteAllText(fault, """
                    services:
                      init:
                        environment:
                          PATH: /test-bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/usr/share/dotnet
                        volumes:
                          - ./test-bin:/test-bin:ro
                    """);
                AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--force-recreate", "--no-deps", "-d", "init"));
                await AssertHeldAsync();
                await ReleaseAsync("17");
                await WaitUntilAsync(async ct => (await ReadinessAsync(directory, ct)).Output.Contains("\"process-exit\"", StringComparison.Ordinal),
                    cancellation);
                await AssertNotReadyAsync(directory, "initialization-failed", "process-exit", cancellation);

                AssertSucceeded(await ComposeAsync(directory, cancellation, "restart", "init"));
                await AssertHeldAsync();
                await ReleaseAsync("0");
                await WaitUntilAsync(async ct => (await ReadinessAsync(directory, ct)).Output.EndsWith("\n200", StringComparison.Ordinal),
                    cancellation);
                File.Delete(fault);
                AssertSucceeded(await ComposeAsync(directory, cancellation, "up", "--no-build", "--force-recreate", "--no-deps", "-d", "init"));

                async Task AssertHeldAsync()
                {
                    await WaitUntilAsync(async ct =>
                        (await ComposeAsync(directory, ct, "exec", "-T", "init", "test", "-f", "/tmp/steps-completed")).ExitCode == 0,
                        cancellation);
                    await AssertNotReadyAsync(directory, "initializing", "bootstrap", cancellation);
                }

                async Task ReleaseAsync(string exitCode) =>
                    AssertSucceeded(await ComposeAsync(directory, cancellation, "exec", "-T", "init", "sh", "-ec",
                        $"echo {exitCode} > /tmp/exit-code"));
            }

            await VerifyAutomaticRestartAsync(stamp.FullName, containers["platform"].GetProperty("Id").GetString()!,
                containers["init"].GetProperty("Id").GetString()!, cancellation);
        }
        finally
        {
            await RemoveStampAsync(stamp);
        }
    }

    private static async Task RemoveStampAsync(DirectoryInfo stamp)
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

    private static async Task VerifyAutomaticRestartAsync(string directory, string platform, string init, CancellationToken cancellation)
    {
        var analysis = Guid.NewGuid();
        await SqlAsync(directory, $"""
            WITH member AS (SELECT id FROM app.member WHERE is_administrator LIMIT 1),
                team AS (
                    INSERT INTO app.team (id, name, created_at)
                    VALUES (gen_random_uuid(), 'Recovery team', now()) RETURNING id
                ),
                match AS (
                    INSERT INTO app.match (id, team_id, title, created_by, created_at)
                    SELECT gen_random_uuid(), team.id, 'Recovery match', member.id, now() FROM team, member RETURNING id
                ),
                video AS (
                    INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key,
                                           inspection_state, size_bytes, created_at)
                    SELECT gen_random_uuid(), match.id, member.id, 'recovery.mp4', 'source', 'playback', 'accepted', 1, now()
                    FROM match, member RETURNING id
                )
            INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
            SELECT '{analysis}', video.id, member.id, 'waiting', now(), now() FROM video, member;
            """, cancellation);
        var job = Guid.Empty;
        await WaitUntilAsync(async ct => Guid.TryParse(await SqlAsync(directory, $$"""
            SELECT j.id FROM app.analysis a JOIN wfc."Workflow" w ON w."InstanceId"::text = a.workflow_instance_id
            JOIN app.job j ON j.analysis_id = a.id AND j.id = (w."Data"::jsonb->>'JobId')::uuid
            JOIN wfc."Subscription" s ON s."WorkflowId" = a.workflow_instance_id
                AND s."EventName" = 'job-attempt-ended' AND s."EventKey" = replace(j.id::text, '-', '')
            WHERE a.id = '{{analysis}}' AND a.stage = 'waiting' AND j.kind = 'detection' AND j.state = 'available';
            """, ct), out job) && job != Guid.Empty, cancellation);

        AssertSucceeded(await RunDockerAsync(directory, ["pause", init], cancellation));
        try
        {
            AssertSucceeded(await RunDockerAsync(directory,
                ["exec", platform, "sh", "-ec", """pid=$(cat /proc/1/task/1/children); kill -KILL "${pid%% *}" """], cancellation));
            await WaitUntilAsync(async ct =>
            {
                var restarted = await RunDockerAsync(directory, ["inspect", "--format", "{{.RestartCount}}", platform], ct);
                AssertSucceeded(restarted);
                var ready = await ReadinessAsync(directory, ct);
                return restarted.Output.Trim() == "1" && ready.ExitCode == 0
                    && ready.Output.Contains("initializing", StringComparison.Ordinal);
            }, cancellation);
            await AssertNotReadyAsync(directory, "initializing", "bootstrap", cancellation);
            // Model a terminal attempt committed without publishing its outcome.
            Assert.Equal(job.ToString(), await SqlAsync(directory, $"""
                WITH manager AS (
                    INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
                    SELECT gen_random_uuid(), 'Recovery manager', 'manager@example.org', uuid_send(gen_random_uuid()),
                           'active', requested_by, now() FROM app.analysis WHERE id = '{analysis}' RETURNING id
                ), failed AS (
                    UPDATE app.job SET state = 'failed', attempt_count = 3, failure_reason = 'Test outcome', version = version + 1
                    WHERE id = '{job}' AND analysis_id = '{analysis}' AND state = 'available' RETURNING id
                )
                INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
                SELECT gen_random_uuid(), failed.id, 3, manager.id, uuid_send(gen_random_uuid()), now(), now(), 'failed'
                FROM failed, manager RETURNING job_id;
                """, cancellation));
            Assert.Equal("failed|failed", await SqlAsync(directory, $"""
                SELECT j.state, a.result FROM app.job j JOIN app.job_attempt a ON a.job_id = j.id
                WHERE j.id = '{job}' AND a.attempt_number = j.attempt_count AND a.ended_at IS NOT NULL;
                """, cancellation));
        }
        finally
        {
            AssertSucceeded(await RunDockerAsync(directory, ["unpause", init], CancellationToken.None));
        }

        await WaitUntilAsync(async ct =>
        {
            var ready = await ReadinessAsync(directory, ct);
            return ready.ExitCode == 0 && ready.Output.EndsWith("\n200", StringComparison.Ordinal);
        }, cancellation);
        await WaitUntilAsync(async ct =>
            await SqlAsync(directory, $"SELECT stage FROM app.analysis WHERE id = '{analysis}';", ct) == "failed", cancellation);
    }

    private static async Task<string> SqlAsync(string directory, string sql, CancellationToken cancellation)
    {
        var result = await ComposeAsync(directory, cancellation, "exec", "-T", "postgres", "psql", "-U", "herberger",
            "-d", "herberger", "-v", "ON_ERROR_STOP=1", "-Atq", "-c", sql);
        AssertSucceeded(result);
        return result.Output.Trim();
    }

    private static async Task WaitUntilAsync(Func<CancellationToken, Task<bool>> predicate, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (!await predicate(timeout.Token))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
        }
    }

    private static Task<CommandResult> ReadinessAsync(string directory, CancellationToken cancellation) =>
        ComposeAsync(directory, cancellation, "exec", "-T", "platform", "curl",
            "-ksS", "--max-time", "5", "--write-out", "\n%{http_code}", "https://localhost:8443/health/ready");

    private static async Task AssertNotReadyAsync(string directory, string status, string check, CancellationToken cancellation)
    {
        await WaitForLiveAsync(directory, cancellation);
        var ready = await ReadinessAsync(directory, cancellation);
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
        File.Copy(Path.Combine(_workload, "compose.yaml"), Path.Combine(directory, "compose.yaml"));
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
            File.Copy(Path.Combine(_workload, "compose.smtp-auth.yaml"), Path.Combine(directory, "compose.smtp-auth.yaml"));
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(Path.Combine(secrets, "tls_certificate"), certificate.Export(X509ContentType.Pkcs12, certificatePassword));
    }

    private static Task<CommandResult> ComposeAsync(string directory, CancellationToken cancellation, params string[] args)
    {
        var files = new List<string>();
        if (!args.Contains("-f", StringComparer.Ordinal) && File.Exists(Path.Combine(directory, "secrets", "smtp_password")))
        {
            files.AddRange(["-f", "compose.yaml", "-f", "compose.smtp-auth.yaml"]);
            if (File.Exists(Path.Combine(directory, "compose.override.yaml")))
            {
                files.AddRange(["-f", "compose.override.yaml"]);
            }
        }

        return RunDockerAsync(directory,
            ["compose", "--project-name", Path.GetFileName(directory).ToLowerInvariant(), "--env-file", "operator.env", .. files, .. args], cancellation);
    }

    private static async Task<CommandResult> RunDockerAsync(string directory, string[] args, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo("docker")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // Test the stamp's defaults, not image overrides exported by an operator.
        start.Environment.Remove("HERBERGER_RUSTFS_IMAGE");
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
