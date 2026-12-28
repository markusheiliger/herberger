#pragma warning disable ASPIRECERTIFICATES001 // Aspire's local development certificate provisioning.

using Herberger.Platform.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

// Development secrets are generated once and kept in the AppHost's user secrets.
var postgresPassword = builder.AddParameter("postgres-password", new GenerateParameterDefault { MinLength = 24, Special = false }, secret: true, persist: true);
var s3AccessKey = builder.AddParameter("s3-access-key", new GenerateParameterDefault { MinLength = 20, Special = false }, secret: true, persist: true);
var s3SecretKey = builder.AddParameter("s3-secret-key", new GenerateParameterDefault { MinLength = 40, Special = false }, secret: true, persist: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithImageSHA256("e3d24f6906d0760bf4da0dae872415391ededefad23fd471c47dc53b0ddf3c42")
    .WithDataVolume("herberger-dev-postgres");
var database = postgres.AddDatabase("herberger");

var rustfs = builder.AddContainer("rustfs", "rustfs/rustfs")
    .WithImageSHA256("2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620")
    .WithEnvironment("RUSTFS_ACCESS_KEY", s3AccessKey)
    .WithEnvironment("RUSTFS_SECRET_KEY", s3SecretKey)
    .WithEnvironment("RUSTFS_VOLUMES", "/data")
    .WithVolume("herberger-dev-rustfs", "/data")
    .WithHttpEndpoint(targetPort: 9000, name: "s3")
    .WithHttpHealthCheck("/health", endpointName: "s3");

var managementUi = builder.AddViteApp("management-ui", "../Herberger.Platform.ManagementUi")
    .WithNpm(install: false)
    .WithHttpsDeveloperCertificate()
    .WithDeveloperCertificateTrust(true)
    .WithEndpoint("http", endpoint => endpoint.UriScheme = "https")
    .WithEnvironment("HERBERGER_REQUIRE_VITE_HTTPS", "true")
    .WithHttpHealthCheck("/", endpointName: "http");
var publicUrl = managementUi.GetEndpoint("http");

var initialize = builder.AddDotnetProject("initialize", PlatformProject)
    .WithArgs("initialize")
    .WithPlatformConfiguration(database, rustfs, s3AccessKey, s3SecretKey)
    .WithEnvironment("Herberger__PublicBaseUrl", publicUrl)
    .WaitFor(database)
    .WaitFor(rustfs);

var platform = builder.AddDotnetProject("platform", PlatformProject)
    .WithHttpEndpoint(name: "http")
    // Vite forwards to HTTPS so ASP.NET can issue the secure Management cookies.
    .WithHttpsEndpoint(name: "https")
    .WithPlatformConfiguration(database, rustfs, s3AccessKey, s3SecretKey)
    .WithEnvironment("Herberger__PublicBaseUrl", publicUrl)
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WaitForCompletion(initialize);

managementUi
    .WithReference(platform.GetEndpoint("https"))
    .WaitFor(platform);

builder.Build().Run();

/// <summary>The AppHost entry point; public so the integration suite can start it.</summary>
public static partial class Program
{
    private const string PlatformProject = "../Herberger.Platform.Api/Herberger.Platform.Api.csproj";
}
