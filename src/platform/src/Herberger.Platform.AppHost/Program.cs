using Herberger.Platform.AppHost;

// Local development only: PostgreSQL, RustFS, one-shot initialization, the Platform and the Vite development
// server. Staff and the Client are never orchestrated here; they reach the Platform only through its published
// interfaces (FR-040). Nothing here is a production deployment definition or a support claim.
var builder = DistributedApplication.CreateBuilder(args);

// Development secrets are generated once and kept in the AppHost's user secrets.
var postgresPassword = builder.AddParameter("postgres-password", new GenerateParameterDefault { MinLength = 24, Special = false }, secret: true, persist: true);
var s3AccessKey = builder.AddParameter("s3-access-key", new GenerateParameterDefault { MinLength = 20, Special = false }, secret: true, persist: true);
var s3SecretKey = builder.AddParameter("s3-secret-key", new GenerateParameterDefault { MinLength = 40, Special = false }, secret: true, persist: true);

var postgres = builder.AddPostgres("postgres", password: postgresPassword).WithDataVolume("herberger-dev-postgres");
var database = postgres.AddDatabase("herberger");

var rustfs = builder.AddContainer("rustfs", "rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620")
    .WithEnvironment("RUSTFS_ACCESS_KEY", s3AccessKey)
    .WithEnvironment("RUSTFS_SECRET_KEY", s3SecretKey)
    .WithEnvironment("RUSTFS_VOLUMES", "/data")
    .WithVolume("herberger-dev-rustfs", "/data")
    .WithHttpEndpoint(targetPort: 9000, name: "s3")
    .WithHttpHealthCheck("/health", endpointName: "s3");

var initialize = builder.AddDotnetProject("initialize", PlatformProject)
    .WithArgs("initialize")
    .WithPlatformConfiguration(database, rustfs, s3AccessKey, s3SecretKey)
    .WaitFor(database)
    .WaitFor(rustfs);

var platform = builder.AddDotnetProject("platform", PlatformProject)
    .WithHttpEndpoint(name: "http")
    .WithHttpsEndpoint(name: "https")
    .WithPlatformConfiguration(database, rustfs, s3AccessKey, s3SecretKey)
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WaitForCompletion(initialize);

#pragma warning disable ASPIRECERTIFICATES001 // Aspire configures the localhost certificate for Vite in development only.
var managementUi = builder.AddViteApp("management-ui", "../Herberger.Platform.ManagementUi")
    .WithHttpsDeveloperCertificate()
    .WithDeveloperCertificateTrust(true)
    .WithReference(platform.GetEndpoint("https"))
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WaitFor(platform);
#pragma warning restore ASPIRECERTIFICATES001

// Aspire upgrades the Vite endpoint's scheme to HTTPS but keeps its original name.
var managementEndpoint = managementUi.GetEndpoint("http");
initialize.WithEnvironment("Herberger__PublicBaseUrl", managementEndpoint);
platform.WithEnvironment("Herberger__PublicBaseUrl", managementEndpoint);

builder.Build().Run();

/// <summary>The AppHost entry point; public so the integration suite can start it (T109).</summary>
public static partial class Program
{
    private const string PlatformProject = "../Herberger.Platform.Api/Herberger.Platform.Api.csproj";
}
