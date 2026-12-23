using System.Reflection;
using FluentMigrator;
using FluentMigrator.Runner;
using FluentMigrator.Runner.VersionTableInfo;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// Applies the <c>app</c> schema migrations, each in its own transaction (research R8).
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
