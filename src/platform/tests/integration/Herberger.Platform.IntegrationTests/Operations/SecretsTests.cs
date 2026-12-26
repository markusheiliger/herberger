using System.Diagnostics;
using System.Globalization;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.ContractTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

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
    private const string ValidPublicBaseUrl = "https://club.example.org";

    private readonly string _secrets = Directory.CreateTempSubdirectory("herberger-secrets-").FullName;

    [Fact]
    public async Task Initialize_without_a_required_secret_fails_naming_it()
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey));

        var run = await RunPlatformAsync(["initialize"], ("s3_secret_key", SecretKey));

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("'configuration'", run.Output, StringComparison.Ordinal);
        Assert.Contains("s3_secret_key", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Fact]
    public async Task Platform_without_a_required_secret_does_not_start_and_names_it()
    {
        WriteSecrets(("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var run = await RunPlatformAsync([], ("postgres_password", PostgresPassword));

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("postgres_password", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unreadable_secret_fails_startup_and_is_named(bool initialize)
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey));
        Directory.CreateDirectory(Path.Combine(_secrets, "s3_secret_key"));

        var run = await RunPlatformAsync(initialize ? ["initialize"] : []);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("s3_secret_key", run.Output, StringComparison.Ordinal);
        Assert.Contains("could not be read", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Theory]
    [InlineData("http://plain-http.example.org/stamp", true)]
    [InlineData("http://plain-http.example.org/stamp", false)]
    [InlineData("relative-stamp-url", true)]
    [InlineData("relative-stamp-url", false)]
    [InlineData("https://[invalid-host]/stamp", true)]
    [InlineData("https://[invalid-host]/stamp", false)]
    [InlineData("https://club.example.org/?tracking=value", true)]
    [InlineData("https://club.example.org/?tracking=value", false)]
    [InlineData("https://club.example.org/#section", true)]
    [InlineData("https://club.example.org/#section", false)]
    [InlineData("https://club.example.org/stamp", true)]
    [InlineData("https://club.example.org/stamp", false)]
    [InlineData("https://club.example.org/stamp/", true)]
    [InlineData("https://club.example.org/stamp/", false)]
    [InlineData("https://club.example.org/stamp/../", true)]
    [InlineData("https://club.example.org/stamp/../", false)]
    [InlineData("https://operator:password@club.example.org/", true)]
    [InlineData("https://operator:password@club.example.org/", false)]
    public async Task Invalid_public_base_url_stops_initialization_and_startup_without_echoing_it(string url, bool initialize)
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var run = await RunPlatformAsync(initialize ? ["initialize"] : [], ("Herberger__PublicBaseUrl", url));

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(initialize ? "Initialization failed at step 'configuration'" : "Startup failed", run.Output, StringComparison.Ordinal);
        Assert.Contains("Herberger:PublicBaseUrl must be an absolute HTTPS URL at the host root", run.Output, StringComparison.Ordinal);
        Assert.Contains("for example https://club.example.org", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(url, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Theory]
    [InlineData(ValidPublicBaseUrl)]
    [InlineData("https://club.example.org:8443/")]
    public async Task Startup_accepts_an_https_base_url_at_the_host_root(string url)
    {
        await using var app = PlatformHost.Build([
            "--environment=Testing", $"--Herberger:PublicBaseUrl={url}",
            $"--postgres_password={PostgresPassword}", $"--s3_access_key={AccessKey}", $"--s3_secret_key={SecretKey}",
            "--Herberger:ObjectStore:Endpoint=http://127.0.0.1:1",
        ]);

        var configured = app.Services.GetRequiredService<IOptions<HerbergerOptions>>().Value.PublicBaseUrl;
        Assert.Equal(new Uri(url), configured);
    }

    [Fact]
    public async Task Failed_initialization_output_never_contains_secret_values()
    {
        WriteSecrets(("postgres_password", PostgresPassword), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var run = await RunPlatformAsync(["initialize"]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("'migrations'", run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output);
    }

    [Fact]
    public async Task Bucket_failure_output_omits_untrusted_s3_error_fields()
    {
        const string errorCode = "PrivateBackendError";
        const string privatePath = "/private/media-bucket/bootstrap.xml";
        var ct = TestContext.Current.CancellationToken;
        await using var postgres = new PostgresFixture();
        await postgres.InitializeAsync();
        var database = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync());
        var password = database.Password;
        Assert.NotNull(password);
        Assert.NotNull(database.Host);
        Assert.NotNull(database.Database);
        Assert.NotNull(database.Username);
        WriteSecrets(("postgres_password", password), ("s3_access_key", AccessKey), ("s3_secret_key", SecretKey));

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var storage = builder.Build();
        storage.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/xml";
            await context.Response.WriteAsync(
                $"<Error><Code>{errorCode}</Code><Message>Could not read {privatePath}</Message></Error>",
                context.RequestAborted);
        });
        await storage.StartAsync(ct);

        var run = await RunPlatformAsync(["initialize"],
            ("Herberger__Database__Host", database.Host),
            ("Herberger__Database__Port", database.Port.ToString(CultureInfo.InvariantCulture)),
            ("Herberger__Database__Name", database.Database),
            ("Herberger__Database__UserName", database.Username),
            ("Herberger__ObjectStore__Endpoint", Assert.Single(storage.Urls)));

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("Initialization failed at step 'object-store':", run.StandardError, StringComparison.Ordinal);
        Assert.Contains("object-store HTTP 403", run.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain(errorCode, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePath, run.Output, StringComparison.Ordinal);
        AssertNoSecretValues(run.Output, password);
    }

    public void Dispose() => Directory.Delete(_secrets, recursive: true);

    private void WriteSecrets(params (string Name, string Value)[] secrets)
    {
        foreach (var (name, value) in secrets)
        {
            File.WriteAllText(Path.Combine(_secrets, name), value);
        }
    }

    private static void AssertNoSecretValues(string output, string postgresPassword = PostgresPassword)
    {
        foreach (var value in new[] { postgresPassword, AccessKey, SecretKey })
        {
            Assert.DoesNotContain(value, output, StringComparison.Ordinal);
        }
    }

    private async Task<(int ExitCode, string Output, string StandardError)> RunPlatformAsync(
        string[] args, params (string Name, string Value)[] environment)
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
        start.Environment["Herberger__PublicBaseUrl"] = ValidPublicBaseUrl;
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
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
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

        var standardError = await stderr;
        return (process.ExitCode, await stdout + standardError, standardError);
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
