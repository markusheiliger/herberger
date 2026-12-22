using System.Globalization;
using System.Reflection;
using FluentMigrator;
using FluentMigrator.Runner;
using FluentMigrator.Runner.VersionTableInfo;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// Applies the <c>app</c> schema migrations, each in its own transaction, and reports the applied version
/// for readiness (research R8).
/// </summary>
public sealed class MigrationRunner(string connectionString)
{
    public const string Schema = "app";
    public const string VersionTable = "VersionInfo";

    /// <summary>The database the migrations run against; initialization also prepares Workflow Core's schema there.</summary>
    public string ConnectionString { get; } = connectionString;

    /// <summary>The newest migration this build ships; readiness requires the database to be at this version.</summary>
    public static long LatestVersion { get; } = typeof(MigrationRunner).Assembly.GetTypes()
        .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Version ?? 0)
        .Max();

    /// <summary>
    /// Applies every pending migration, or those up to <paramref name="targetVersion"/>. Applying an up-to-date
    /// database changes nothing (FR-036).
    /// </summary>
    public void MigrateUp(long? targetVersion = null)
    {
        using var services = new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(runner => runner
                .AddPostgres()
                .WithGlobalConnectionString(ConnectionString)
                .WithVersionTable(new AppVersionTable())
                .ScanIn(typeof(MigrationRunner).Assembly).For.Migrations())
            .BuildServiceProvider(false);
        using var scope = services.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        if (targetVersion is { } target)
        {
            runner.MigrateUp(target);
        }
        else
        {
            runner.MigrateUp();
        }
    }

    /// <summary>
    /// The newest applied migration: null when initialization has never run (no version table), 0 when it ran but
    /// no migration succeeded.
    /// </summary>
    public static async Task<long?> GetAppliedVersionAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        // PostgreSQL resolves every table in a statement before running it, so the existence check is its own statement.
        await using (var exists = dataSource.CreateCommand($"SELECT to_regclass('{Schema}.\"{VersionTable}\"') IS NOT NULL"))
        {
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
            {
                return null;
            }
        }

        await using var command = dataSource.CreateCommand($"SELECT coalesce(max(\"Version\"), 0) FROM {Schema}.\"{VersionTable}\"");
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private sealed class AppVersionTable : IVersionTableMetaData
    {
        public bool OwnsSchema => true;

        public string SchemaName => Schema;

        public string TableName => VersionTable;

        public string ColumnName => "Version";

        public string DescriptionColumnName => "Description";

        public string UniqueIndexName => "UC_Version";

        public string AppliedOnColumnName => "AppliedOn";

        public bool CreateWithPrimaryKey => false;
    }
}
