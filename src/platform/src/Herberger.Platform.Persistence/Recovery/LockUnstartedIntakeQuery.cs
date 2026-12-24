using Dapper;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Serializes competing starts, then reads the workflow store with a fresh snapshot.</summary>
public static class LockUnstartedIntakeQuery
{
    public static async Task<bool> ExecuteAsync(DbSession session, Guid id, string workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return await LockPendingVideoQuery.ExecuteAsync(session, id, cancellationToken).ConfigureAwait(false)
            && !await session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (SELECT 1 FROM wfc."Workflow" WHERE "WorkflowDefinitionId" = @workflow AND "Reference" = @reference)
            """, new { workflow, reference = id.ToString("N") }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
