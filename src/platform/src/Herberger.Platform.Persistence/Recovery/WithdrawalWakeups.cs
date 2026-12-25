using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class WithdrawalWakeups
{
    public const int BatchSize = 50;

    public static async Task<IReadOnlyList<Guid>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var jobs = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            """
            SELECT job_id FROM app.withdrawal_wakeup
            WHERE not_before <= @now ORDER BY not_before, job_id
            LIMIT @limit FOR UPDATE SKIP LOCKED
            """,
            new { now, limit = BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return jobs.AsList();
    }

    public static Task CompleteAsync(DbSession session, Guid jobId, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "DELETE FROM app.withdrawal_wakeup WHERE job_id = @jobId", new { jobId }, cancellationToken);

    public static Task DeferAsync(DbSession session, Guid jobId, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.withdrawal_wakeup SET not_before = @retryAt WHERE job_id = @jobId",
            new { jobId, retryAt }, cancellationToken);

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
}
