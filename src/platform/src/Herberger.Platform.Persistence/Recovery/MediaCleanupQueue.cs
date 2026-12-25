using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public sealed record MediaDeletionProgress(Guid Id, int TotalObjects, int RemainingObjects, bool Retrying);

public static class MediaCleanupQueue
{
    public static async Task<MediaDeletionProgress> EnqueueAsync(
        DbSession session, IEnumerable<string> objectKeys, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var keys = objectKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        await ExecuteAsync(session, """
            INSERT INTO app.media_cleanup (object_key, not_before)
            SELECT unnest(@keys), @now
            ON CONFLICT (object_key) DO UPDATE SET object_key = excluded.object_key;
            INSERT INTO app.media_deletion (id, total_objects, pending_keys) VALUES (@id, @total, @keys);
            """, new { id, total = keys.Length, keys, now }, cancellationToken).ConfigureAwait(false);
        return new(id, keys.Length, keys.Length, false);
    }

    public static Task<MediaDeletionProgress?> GetProgressAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MediaDeletionProgress>(new CommandDefinition(
            """
            SELECT id, total_objects AS TotalObjects, cardinality(pending_keys) AS RemainingObjects,
                EXISTS (SELECT 1 FROM app.media_cleanup WHERE object_key = ANY(pending_keys) AND retrying) AS Retrying
            FROM app.media_deletion WHERE id = @id
            """, new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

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
        ExecuteAsync(session, """
            UPDATE app.media_deletion SET pending_keys = array_remove(pending_keys, @key)
            WHERE pending_keys @> ARRAY[@key];
            DELETE FROM app.media_cleanup WHERE object_key = @key;
            """, new { key }, cancellationToken);

    public static Task DeferAsync(DbSession session, string key, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.media_cleanup SET not_before = @retryAt WHERE object_key = @key", new { key, retryAt }, cancellationToken);

    public static Task RetryAsync(DbSession session, string key, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, "UPDATE app.media_cleanup SET not_before = @retryAt, retrying = true WHERE object_key = @key",
            new { key, retryAt }, cancellationToken);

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
