using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Processing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// Research R7 risk: Workflow Core must persist to PostgreSQL in the <c>wfc</c> schema on .NET 10
/// and resume a waiting workflow in a new host. If this fails, record an architecture change under
/// constitution Principle V instead of choosing a replacement.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class WorkflowCoreCompatibilityTests(PostgresFixture postgres)
{
    [Fact]
    public async Task A_waiting_workflow_resumes_in_a_new_host_on_the_same_database()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var key = Guid.NewGuid().ToString("N");
        var cancellation = TestContext.Current.CancellationToken;

        string workflowId;
        await using (var first = await StartHostAsync(connectionString))
        {
            var host = first.GetRequiredService<IWorkflowHost>();
            workflowId = await host.StartWorkflow(nameof(CompatibilityWorkflow), new CompatibilityData { Key = key });
            await WaitUntilAsync(first, workflowId, data => data.BeforeRestart, cancellation);
            host.Stop();
        }

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellation);
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'wfc' AND table_type = 'BASE TABLE'",
                connection);
            var tableCount = Assert.IsType<long>(await command.ExecuteScalarAsync(cancellation));
            Assert.True(tableCount > 0, "Workflow Core did not create persistence tables in the wfc schema.");
        }

        await using var second = await StartHostAsync(connectionString);
        var resumedHost = second.GetRequiredService<IWorkflowHost>();
        await resumedHost.PublishEvent("go", key, "resumed");

        var instance = await WaitUntilAsync(second, workflowId, data => data.AfterRestart == "resumed", cancellation);
        Assert.Equal(WorkflowStatus.Complete, instance.Status);
        resumedHost.Stop();
    }

    private static async Task<ServiceProvider> StartHostAsync(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        services.AddWorkflow(options => options.UsePostgreSQL(connectionString, true, true, WorkflowSchema.Name));
        var provider = services.BuildServiceProvider();
        var host = provider.GetRequiredService<IWorkflowHost>();
        host.RegisterWorkflow<CompatibilityWorkflow, CompatibilityData>();
        await host.StartAsync(CancellationToken.None);
        return provider;
    }

    private static async Task<WorkflowInstance> WaitUntilAsync(
        IServiceProvider provider, string workflowId, Func<CompatibilityData, bool> condition, CancellationToken cancellation)
    {
        var persistence = provider.GetRequiredService<IPersistenceProvider>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var instance = await persistence.GetWorkflowInstance(workflowId, timeout.Token);
            if (instance.Data is CompatibilityData data && condition(data))
            {
                return instance;
            }

            await Task.Delay(200, timeout.Token);
        }
    }

    public sealed class CompatibilityData
    {
        public string Key { get; set; } = "";

        public bool BeforeRestart { get; set; }

        public string? AfterRestart { get; set; }
    }

    public sealed class CompatibilityWorkflow : IWorkflow<CompatibilityData>
    {
        public string Id => nameof(CompatibilityWorkflow);

        public int Version => 1;

        public void Build(IWorkflowBuilder<CompatibilityData> builder) => builder
            .StartWith(context => ExecutionResult.Next())
            .Then(context =>
            {
                ((CompatibilityData)context.Workflow.Data).BeforeRestart = true;
                return ExecutionResult.Next();
            })
            .WaitFor("go", data => data.Key)
                .Output(data => data.AfterRestart, step => step.EventData);
    }
}
