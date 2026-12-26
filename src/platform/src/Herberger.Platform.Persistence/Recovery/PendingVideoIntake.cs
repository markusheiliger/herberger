using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class PendingVideoIntake
{
    public static async Task<IReadOnlyList<Guid>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(PendingVideoIntake), nameof(TakeAsync)),
            new { now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task<string?> FindWorkflowAsync(DbSession session, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For(typeof(PendingVideoIntake), nameof(FindWorkflowAsync)),
            new { reference }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task RecordAsync(DbSession session, Guid id, string instanceId, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(PendingVideoIntake), nameof(RecordAsync)), new { id, instanceId }, cancellationToken);

    public static Task DeferAsync(DbSession session, Guid id, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(PendingVideoIntake), nameof(DeferAsync)), new { id, retryAt }, cancellationToken);

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
}
