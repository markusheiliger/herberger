using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing;

/// <summary>
/// Creates or upgrades Workflow Core's own tables in the <c>wfc</c> schema. Runs as part of one-shot
/// initialization (research R8); the serving Platform never migrates it.
/// </summary>
public static class WorkflowStore
{
    public static void EnsureCreated(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddLogging();
        services.AddWorkflow(o => o.UsePostgreSQL(connectionString, canCreateDB: false, canMigrateDB: true, WorkflowSchema.Name));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IPersistenceProvider>().EnsureStoreExists();
    }
}
