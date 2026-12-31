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

    public static ConfigurationManager AddPlatformSecrets(this ConfigurationManager builder, string? directory = null, bool requireFiles = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (requireFiles)
        {
            // Override values from environment, command line and appsettings before adding the file provider.
            builder.AddInMemoryCollection(Required.Append(SmtpPassword).Append(TlsCertificatePassword)
                .Append($"ConnectionStrings:{ConnectionStringName}").Select(key => new KeyValuePair<string, string?>(key, null)));
        }

        var path = directory ?? Environment.GetEnvironmentVariable("HERBERGER_SECRETS_DIR") ?? DefaultDirectory;
        if (!Directory.Exists(path))
        {
            return builder;
        }

        var names = Required.Append(TlsCertificatePassword).ToHashSet(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(builder["Herberger:Smtp:UserName"]))
        {
            names.Add(SmtpPassword);
        }

        foreach (var name in names)
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(path, name));
            }
            catch (FileNotFoundException)
            {
                // Required values are validated after the configuration sources are combined.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new PlatformStartupException($"The secret '{name}' could not be read. Check the mounted file's permissions.");
            }
        }

        builder.AddKeyPerFile(source =>
        {
            source.FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(path);
            source.Optional = true;
            source.IgnoreCondition = name => !names.Contains(name);
        });
        return builder;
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

            if (string.IsNullOrWhiteSpace(configuration[name]))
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
            .Where(v => !string.IsNullOrEmpty(v))
            .Select(v => v!)
            .OrderByDescending(v => v.Length)
            .ToArray();
    }
}
