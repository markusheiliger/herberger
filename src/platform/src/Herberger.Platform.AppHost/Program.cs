using Herberger.Platform.AppHost;

// Local development only: PostgreSQL, RustFS, one-shot initialization, the Platform and the Vite development
// server. Staff and the Client are never orchestrated here; they reach the Platform only through its published
// interfaces (FR-040). Nothing here is a production deployment definition or a support claim.
var builder = DistributedApplication.CreateBuilder(args);
var initializationState = Path.Combine(builder.AppHostDirectory, "obj", "initialization.state");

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
    .WithEnvironment("HERBERGER_INITIALIZATION_STATE", initializationState)
    .WaitFor(database)
    .WaitFor(rustfs);

var platform = builder.AddDotnetProject("platform", PlatformProject)
    .WithHttpEndpoint(name: "http")
    .WithPlatformConfiguration(database, rustfs, s3AccessKey, s3SecretKey)
    .WithEnvironment("HERBERGER_INITIALIZATION_STATE", initializationState)
    .WithHttpHealthCheck("/health/ready", endpointName: "http")
    .WaitForCompletion(initialize);

var managementUi = builder.AddViteApp("management-ui", "../Herberger.Platform.ManagementUi")
    .WithReference(platform)
    .WaitFor(platform)
    .WithHttpHealthCheck("/health/ready", endpointName: "http");

platform.WithEnvironment("Herberger__PublicBaseUrl", managementUi.GetEndpoint("http"));

builder.Build().Run();

/// <summary>The AppHost entry point; public so the integration suite can start it.</summary>
public static partial class Program
{
    private const string PlatformProject = "../Herberger.Platform.Api/Herberger.Platform.Api.csproj";
}
