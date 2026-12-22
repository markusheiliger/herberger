using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.Storage;

public static class StorageServiceCollectionExtensions
{
    /// <summary>Registers the private object store from the <c>Herberger:ObjectStore</c> section and the S3 secrets.</summary>
    public static IServiceCollection AddPlatformStorage(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<ObjectStoreOptions>()
            .Bind(configuration.GetSection("Herberger:ObjectStore"))
            .Configure(o =>
            {
                o.AccessKey ??= configuration["s3_access_key"];
                o.SecretKey ??= configuration["s3_secret_key"];
            })
            .Validate(o => o.Endpoint is not null, "Herberger:ObjectStore:Endpoint is required.")
            .Validate(o => !string.IsNullOrEmpty(o.AccessKey), "The secret 's3_access_key' is missing.")
            .Validate(o => !string.IsNullOrEmpty(o.SecretKey), "The secret 's3_secret_key' is missing.")
            .ValidateOnStart();
        services.AddSingleton<ObjectStore>();
        return services;
    }
}
