using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class AnalysisWorkflowSubmission
{
    public static Task<bool> LockPendingAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            """
            SELECT true FROM app.analysis
            WHERE id = @id AND workflow_instance_id IS NULL AND stage NOT IN ('completed', 'failed', 'withdrawn')
            FOR NO KEY UPDATE
            """,
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task<string?> FindInstanceAsync(DbSession session, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """
            SELECT "InstanceId"::text FROM wfc."Workflow"
            WHERE "WorkflowDefinitionId" = 'analysis' AND "Reference" = @reference
            ORDER BY "CreateTime", "InstanceId" LIMIT 1
            """,
            new { reference }, session.Transaction, cancellationToken: cancellationToken));
    }
}
