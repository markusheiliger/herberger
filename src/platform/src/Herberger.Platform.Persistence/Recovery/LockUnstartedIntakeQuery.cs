using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Serializes competing starts, then reads the workflow store with a fresh snapshot.</summary>
public static class LockUnstartedIntakeQuery
{
    public static async Task<bool> ExecuteAsync(DbSession session, Guid id, string workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var pending = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT id FROM app.video WHERE id = @id AND deleted_at IS NULL AND inspection_state = 'pending' FOR UPDATE
            """, new { id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return pending is not null && !await session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (SELECT 1 FROM wfc."Workflow" WHERE "WorkflowDefinitionId" = @workflow AND "Reference" = @reference)
            """, new { workflow, reference = id.ToString("N") }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
