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
            SqlResource.For(typeof(WithdrawalWakeups), nameof(TakeAsync)),
            new { now, limit = BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return jobs.AsList();
    }

    public static Task CompleteAsync(DbSession session, Guid jobId, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(WithdrawalWakeups), nameof(CompleteAsync)), new { jobId }, cancellationToken);

    public static Task DeferAsync(DbSession session, Guid jobId, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(WithdrawalWakeups), nameof(DeferAsync)),
            new { jobId, retryAt }, cancellationToken);

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
}
