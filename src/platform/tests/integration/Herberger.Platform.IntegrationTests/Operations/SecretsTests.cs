using System.Diagnostics;
using Herberger.Platform.ContractTests.Infrastructure;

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

    [Theory]
    [InlineData("initialize")]
    [InlineData("serve")]
    public async Task A_secret_that_cannot_be_read_names_the_secret(string mode)
    {
        WriteRequiredSecrets();
        var path = Path.Combine(_secrets, "s3_secret_key");
        File.Delete(path);
        File.CreateSymbolicLink(path, path);

        var run = await RunPlatformAsync(mode);

        AssertFailure(run, "s3_secret_key");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://club.example.org")]
    [InlineData("https://club.example.org/members")]
    [InlineData("https://club.example.org/?x=1")]
    [InlineData("https://club.example.org/#members")]
    [InlineData("https://alice:password@club.example.org")]
    public async Task Missing_or_invalid_public_origin_is_rejected_in_both_modes(string? origin)
    {
        WriteRequiredSecrets();
        var settings = new Dictionary<string, string?> { ["Herberger__PublicBaseUrl"] = origin };
        foreach (var mode in new[] { "initialize", "serve" })
        {
            AssertFailure(await RunPlatformAsync(mode, settings), "Herberger:PublicBaseUrl");
        }
    }

    [Fact]
    public async Task Smtp_password_is_required_only_with_a_nonblank_username()
    {
        WriteRequiredSecrets();
        var settings = new Dictionary<string, string?> { ["Herberger__Smtp__UserName"] = "mailer" };
        foreach (var mode in new[] { "initialize", "serve" })
        {
            AssertFailure(await RunPlatformAsync(mode, settings), "smtp_password");
        }

        settings["Herberger__Smtp__UserName"] = "   ";
        var run = await RunPlatformAsync("initialize", settings);
        AssertFailure(run, "'migrations'");
        Assert.DoesNotContain("smtp_password", run.Output, StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(_secrets, recursive: true);

    private void WriteRequiredSecrets() =>
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

    private static void AssertFailure((int ExitCode, string Output) run, string setting)
    {
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(setting, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("The Platform is ready", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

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

    private async Task<(int ExitCode, string Output)> RunPlatformAsync(
        string mode = "serve", IReadOnlyDictionary<string, string?>? settings = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(PlatformExecutable());
        if (mode == "initialize")
        {
            start.ArgumentList.Add(mode);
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
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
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
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout + await stderr);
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
}
