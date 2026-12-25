using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class MediaCleanupQueue
{
    public static Task EnqueueAsync(DbSession session, IEnumerable<string> keys, DateTimeOffset now, CancellationToken cancellationToken) =>
        ExecuteAsync(session,
            "INSERT INTO app.media_cleanup (object_key, not_before) SELECT unnest(@keys), @now ON CONFLICT DO NOTHING",
            new { keys = keys.ToArray(), now }, cancellationToken);

    public static async Task<IReadOnlyList<string>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            """
            SELECT object_key FROM app.media_cleanup
            WHERE not_before <= @now ORDER BY not_before, object_key
            LIMIT 25 FOR UPDATE SKIP LOCKED
            """,
            new { now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }

    public static Task CompleteAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "DELETE FROM app.media_cleanup WHERE object_key = @key", new { key }, cancellationToken);

    public static Task DeferAsync(DbSession session, string key, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.media_cleanup SET not_before = @retryAt WHERE object_key = @key", new { key, retryAt }, cancellationToken);

    public static Task LockObjectAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "SELECT pg_advisory_xact_lock(hashtextextended(@key, 135))", new { key }, cancellationToken);

    public static Task<bool> TryLockObjectAsync(DbSession session, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            "SELECT pg_try_advisory_xact_lock(hashtextextended(@key, 135))", new { key }, session.Transaction, cancellationToken: cancellationToken));
    }

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
    }
}
