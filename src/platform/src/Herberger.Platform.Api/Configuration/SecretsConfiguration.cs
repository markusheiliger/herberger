using Npgsql;

namespace Herberger.Platform.Api.Configuration;

/// <summary>A startup failure that is safe to print: it names what is wrong but never a secret value.</summary>
public sealed class PlatformStartupException(string message) : Exception(message);

/// <summary>
/// Compose secrets mounted as key-per-file files under <c>/run/secrets</c> (research R9).
/// Deployed stamps only accept secrets from files; local orchestration and tests may supply settings.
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

    public static IConfigurationBuilder AddPlatformSecrets(
        this IConfigurationBuilder builder, bool allowDevelopmentSettings, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var path = directory ?? Environment.GetEnvironmentVariable("HERBERGER_SECRETS_DIR") ?? DefaultDirectory;
        if (allowDevelopmentSettings)
        {
            return builder.AddKeyPerFile(path, optional: true);
        }

        return builder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PostgresPassword] = ReadSecret(path, PostgresPassword),
            [S3AccessKey] = ReadSecret(path, S3AccessKey),
            [S3SecretKey] = ReadSecret(path, S3SecretKey),
            [SmtpPassword] = ReadSecret(path, SmtpPassword),
            [TlsCertificatePassword] = ReadSecret(path, TlsCertificatePassword),
            [$"ConnectionStrings:{ConnectionStringName}"] = null,
            ["Herberger:ObjectStore:AccessKey"] = null,
            ["Herberger:ObjectStore:SecretKey"] = null,
            ["Herberger:Smtp:Password"] = null,
        });
    }

    private static string? ReadSecret(string directory, string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(directory, name)).TrimEnd('\r', '\n');
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PlatformStartupException($"The secret '{name}' could not be read. Check the secret file and its permissions.");
        }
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
        return new[] { PostgresPassword, S3AccessKey, S3SecretKey, SmtpPassword, TlsCertificatePassword }
            .Select(name => configuration[name])
            .Where(v => !string.IsNullOrEmpty(v) && v.Length >= 4)
            .Select(v => v!)
            .ToArray();
    }
}
