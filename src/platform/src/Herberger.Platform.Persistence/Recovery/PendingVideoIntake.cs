using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class PendingVideoIntake
{
    public static async Task<IReadOnlyList<Guid>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT id FROM app.video WHERE inspection_state = 'pending' AND deleted_at IS NULL
              AND intake_workflow_id IS NULL AND intake_not_before <= @now
            ORDER BY intake_not_before, created_at, id LIMIT 10 FOR UPDATE SKIP LOCKED
            """,
            new { now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task<string?> FindWorkflowAsync(DbSession session, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """SELECT "InstanceId"::text FROM wfc."Workflow" WHERE "Reference" = @reference LIMIT 1""",
            new { reference }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task RecordAsync(DbSession session, Guid id, string instanceId, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.video SET intake_workflow_id = @instanceId WHERE id = @id", new { id, instanceId }, cancellationToken);

    public static Task DeferAsync(DbSession session, Guid id, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.video SET intake_not_before = @retryAt WHERE id = @id", new { id, retryAt }, cancellationToken);

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
}
