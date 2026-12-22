namespace Herberger.Platform.AppHost;

/// <summary>The development configuration shared by the <c>initialize</c> run and the Platform.</summary>
internal static class PlatformConfiguration
{
    /// <summary>A development club with a placeholder relay; queued email shows up under Email deliveries.</summary>
    public static IResourceBuilder<T> WithPlatformConfiguration<T>(
        this IResourceBuilder<T> project,
        IResourceBuilder<PostgresDatabaseResource> database,
        IResourceBuilder<ContainerResource> rustfs,
        IResourceBuilder<ParameterResource> s3AccessKey,
        IResourceBuilder<ParameterResource> s3SecretKey)
        where T : IResourceWithEnvironment =>
        project
            .WithReference(database, ConnectionName)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("s3_access_key", s3AccessKey)
            .WithEnvironment("s3_secret_key", s3SecretKey)
            .WithEnvironment("Herberger__ObjectStore__Endpoint", rustfs.GetEndpoint("s3"))
            .WithEnvironment("Herberger__ObjectStore__Bucket", "herberger")
            .WithEnvironment("Herberger__Club__Name", "Development club")
            .WithEnvironment("Herberger__Club__FirstAdministratorEmail", "admin@herberger.localhost")
            .WithEnvironment("Herberger__PublicBaseUrl", "http://localhost:5173")
            .WithEnvironment("Herberger__Smtp__Host", "localhost")
            .WithEnvironment("Herberger__Smtp__Port", "2525")
            .WithEnvironment("Herberger__Smtp__UseStartTls", "false")
            .WithEnvironment("Herberger__Smtp__From", "platform@herberger.localhost");

    /// <summary>The connection string name the Platform reads in local orchestration.</summary>
    private const string ConnectionName = "herberger";
}
