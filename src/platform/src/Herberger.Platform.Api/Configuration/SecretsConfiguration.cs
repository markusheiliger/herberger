using Npgsql;

namespace Herberger.Platform.Api.Configuration;

/// <summary>A startup failure that is safe to print: it names what is wrong but never a secret value.</summary>
public sealed class PlatformStartupException(string message) : Exception(message);

/// <summary>
/// Compose secrets mounted as files under <c>/run/secrets</c>, read with the key-per-file provider (research R9).
/// Secrets are never read from environment variables.
/// </summary>
public static class SecretsConfiguration
{
    public const string DefaultDirectory = "/run/secrets";
    public const string PostgresPassword = "postgres_password";
    public const string S3AccessKey = "s3_access_key";
    public const string S3SecretKey = "s3_secret_key";
    public const string SmtpPassword = "smtp_password";
    public const string TlsCertificate = "tls_certificate";
    public const string TlsCertificatePassword = "tls_certificate_password";

    /// <summary>The connection string for tests and local orchestration, which already contains credentials.</summary>
    public const string ConnectionStringName = "herberger";

    /// <summary>Secrets the Platform and <c>initialize</c> cannot run without.</summary>
    public static readonly IReadOnlyList<string> Required = [PostgresPassword, S3AccessKey, S3SecretKey];

    private static readonly string[] _textSecrets = [PostgresPassword, S3AccessKey, S3SecretKey, SmtpPassword, TlsCertificatePassword];

    public static IConfigurationBuilder AddPlatformSecrets(
        this IConfigurationBuilder builder, bool allowLocalOverrides, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!allowLocalOverrides)
        {
            // Mask conventional configuration sources before adding the mounted files.
            builder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [PostgresPassword] = null,
                [S3AccessKey] = null,
                [S3SecretKey] = null,
                [SmtpPassword] = null,
                [TlsCertificatePassword] = null,
                [$"ConnectionStrings:{ConnectionStringName}"] = null,
                ["Herberger:ObjectStore:AccessKey"] = null,
                ["Herberger:ObjectStore:SecretKey"] = null,
                ["Herberger:Smtp:Password"] = null,
            });
        }

        var path = directory ?? Environment.GetEnvironmentVariable("HERBERGER_SECRETS_DIR") ?? DefaultDirectory;
        if (!allowLocalOverrides && Directory.Exists(path))
        {
            foreach (var name in _textSecrets.Append(TlsCertificate))
            {
                var file = Path.Combine(path, name);
                try
                {
                    using var stream = File.OpenRead(file);
                }
                catch (FileNotFoundException)
                {
                    // Required secrets are checked after the configuration sources are loaded.
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new PlatformStartupException($"The secret '{name}' could not be read. Check the mounted file and its permissions.");
                }
            }
        }

        return Directory.Exists(path) ? builder.AddKeyPerFile(path, optional: true) : builder;
    }

    /// <summary>Stops startup with a message naming the first missing secret, never showing any value.</summary>
    public static void EnsureRequiredSecrets(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var hasConnectionString = !string.IsNullOrEmpty(configuration.GetConnectionString(ConnectionStringName));
        foreach (var name in Required)
        {
            if (name == PostgresPassword && hasConnectionString)
            {
                continue;
            }

            if (string.IsNullOrEmpty(configuration[name]))
            {
                throw new PlatformStartupException(
                    $"The secret '{name}' is missing. Mount it as a file under {DefaultDirectory} (see the deploy README).");
            }
        }
    }

    /// <summary>Builds the PostgreSQL connection string from configuration and the password secret.</summary>
    public static string GetConnectionString(IConfiguration configuration, DatabaseOptions database)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(database);
        var configured = configuration.GetConnectionString(ConnectionStringName);
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = database.Host,
            Port = database.Port,
            Database = database.Name,
            Username = database.UserName,
            Password = configuration[PostgresPassword],
        }.ConnectionString;
    }

    /// <summary>Every configured secret value, so log output can be redacted.</summary>
    public static IReadOnlyList<string> SecretValues(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return _textSecrets
            .Select(name => configuration[name])
            .Where(v => !string.IsNullOrEmpty(v) && v.Length >= 4)
            .Select(v => v!)
            .ToArray();
    }
}
