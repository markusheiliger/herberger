using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Unfinished analyses without a recorded workflow.</summary>
public static class ListUnstartedAnalysesQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnstartedAnalysesQuery)),
            null,
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    /// <summary>Locks a pending request and then checks for a previous start using a fresh snapshot.</summary>
    public static async Task<(bool Pending, string? InstanceId)> LockAsync(
        DbSession session, Guid id, string workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var locked = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT id FROM app.analysis
            WHERE id = @id AND workflow_instance_id IS NULL AND stage NOT IN ('completed', 'failed', 'withdrawn')
            FOR UPDATE
            """, new { id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (locked is null)
        {
            return (false, null);
        }

        var instance = await session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """
            SELECT "InstanceId"::text FROM wfc."Workflow"
            WHERE "WorkflowDefinitionId" = @workflow AND "Reference" = @reference
            """, new { workflow, reference = id.ToString("N") }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return (true, instance);
    }
}
