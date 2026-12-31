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

var rustfs = builder.AddContainer("rustfs", "rustfs/rustfs", "latest")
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

var managementUi = builder.AddViteApp("management-ui", "../Herberger.Platform.ManagementUi")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.Name = "https";
        endpoint.UriScheme = "https";
    })
    .WithReference(platform.GetEndpoint("https"))
    .WithHttpHealthCheck("/", endpointName: "https")
    .WaitFor(platform);
#pragma warning disable ASPIRECERTIFICATES001 // Aspire's development-only Vite certificate support.
managementUi.WithHttpsDeveloperCertificate();
#pragma warning restore ASPIRECERTIFICATES001

var publicOrigin = managementUi.GetEndpoint("https");
initialize.WithEnvironment("Herberger__PublicBaseUrl", publicOrigin);
platform.WithEnvironment("Herberger__PublicBaseUrl", publicOrigin);

builder.Build().Run();

/// <summary>The AppHost entry point; public so the integration suite can start it.</summary>
public static partial class Program
{
    private const string PlatformProject = "../Herberger.Platform.Api/Herberger.Platform.Api.csproj";
}
