using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Records the Workflow Core instance that runs an analysis.</summary>
public sealed record RecordWorkflowInstanceCommand(Guid Id, string WorkflowInstanceId)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordWorkflowInstanceCommand>(),
            new { Id, WorkflowInstanceId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
