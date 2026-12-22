using Herberger.Platform.Persistence.DataProtection;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Herberger.Platform.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>Registers the club database, the migration runner and the Data Protection key repository.</summary>
    public static IServiceCollection AddPlatformPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionString);
        DapperConfiguration.EnsureConfigured();
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());
        services.AddSingleton<PlatformDatabase>();
        services.AddSingleton<Hosting.PlatformReadiness>();
        services.AddSingleton(_ => new MigrationRunner(connectionString));
        services.AddSingleton<IXmlRepository, PostgresXmlRepository>();
        return services;
    }
}
