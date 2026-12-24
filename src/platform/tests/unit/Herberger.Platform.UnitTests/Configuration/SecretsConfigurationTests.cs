using Herberger.Platform.Api.Configuration;
using Microsoft.Extensions.Configuration;

namespace Herberger.Platform.UnitTests.Configuration;

public sealed class SecretsConfigurationTests
{
    [Fact]
    public void Deployed_stamp_uses_secret_files_and_ignores_other_credential_settings()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, SecretsConfiguration.S3AccessKey), "file-value");
            using var configuration = new ConfigurationManager();
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [SecretsConfiguration.S3AccessKey] = "other-value",
                [SecretsConfiguration.S3SecretKey] = "other-value",
                ["ConnectionStrings:herberger"] = "other-value",
                ["Herberger:ObjectStore:AccessKey"] = "other-value",
                ["Herberger:Smtp:Password"] = "other-value",
                ["Herberger:Smtp:Host"] = "relay.example.test",
            });

            configuration.AddPlatformSecrets(allowDevelopmentSettings: false, directory.FullName);

            Assert.Equal("file-value", configuration[SecretsConfiguration.S3AccessKey]);
            Assert.Null(configuration[SecretsConfiguration.S3SecretKey]);
            Assert.Null(configuration.GetConnectionString("herberger"));
            Assert.Null(configuration["Herberger:ObjectStore:AccessKey"]);
            Assert.Null(configuration["Herberger:Smtp:Password"]);
            Assert.Equal("relay.example.test", configuration["Herberger:Smtp:Host"]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
