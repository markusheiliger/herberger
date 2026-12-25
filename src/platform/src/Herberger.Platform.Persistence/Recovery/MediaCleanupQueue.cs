using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public sealed record MediaDeletionProgress(Guid Id, int TotalObjects, int RemainingObjects, bool Retrying, bool Discovering);

public static class MediaCleanupQueue
{
    public static async Task<MediaDeletionProgress> EnqueueAsync(
        DbSession session, IEnumerable<string> objectKeys, DateTimeOffset now, CancellationToken cancellationToken,
        bool discovering = false, Guid? operationId = null)
    {
        var id = operationId ?? Guid.NewGuid();
        var keys = objectKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        await ExecuteAsync(session, """
            INSERT INTO app.media_cleanup (object_key, not_before)
            SELECT unnest(@keys), @now
            ON CONFLICT (object_key) DO UPDATE SET object_key = excluded.object_key;
            INSERT INTO app.media_deletion (id, total_objects, remaining_objects, discovering) VALUES (@id, @total, @total, @discovering);
            INSERT INTO app.media_deletion_object (deletion_id, object_key) SELECT @id, unnest(@keys);
            """, new { id, total = keys.Length, keys, now, discovering }, cancellationToken).ConfigureAwait(false);
        return new(id, keys.Length, keys.Length, false, discovering);
    }

    public static Task<MediaDeletionProgress?> GetProgressAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MediaDeletionProgress>(new CommandDefinition(
            """
            SELECT id, total_objects AS TotalObjects, remaining_objects AS RemainingObjects,
                EXISTS (
                    SELECT 1 FROM app.media_deletion_object o JOIN app.media_cleanup c USING (object_key)
                    WHERE o.deletion_id = d.id AND o.pending AND c.retrying
                ) AS Retrying, discovering AS Discovering
            FROM app.media_deletion d WHERE id = @id
            """, new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task DiscoverAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken) =>
        ExecuteAsync(session, """
            WITH operation AS MATERIALIZED (
                SELECT id FROM app.media_deletion WHERE discovering ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED
            ), candidates AS MATERIALIZED (
                (SELECT a.id, true AS artifact FROM app.artifact a
                 WHERE a.cleanup_deletion_id = (SELECT id FROM operation)
                 ORDER BY a.id LIMIT 25)
                UNION ALL
                (SELECT u.id, false AS artifact FROM app.upload_session u
                 WHERE u.cleanup_deletion_id = (SELECT id FROM operation)
                 ORDER BY u.id LIMIT 25)
                ORDER BY artifact DESC, id
                LIMIT 25
            ), artifacts AS (
                UPDATE app.artifact a SET cleanup_deletion_id = NULL
                FROM candidates c WHERE c.artifact AND a.id = c.id RETURNING a.object_key
            ), uploads AS (
                UPDATE app.upload_session u SET cleanup_deletion_id = NULL
                FROM candidates c WHERE NOT c.artifact AND u.id = c.id RETURNING u.target_key
            ), added AS (
                INSERT INTO app.media_deletion_object (deletion_id, object_key)
                SELECT (SELECT id FROM operation), keys.object_key
                FROM (SELECT object_key FROM artifacts UNION SELECT target_key FROM uploads) keys
                ON CONFLICT DO NOTHING
                RETURNING object_key
            ), queued AS (
                INSERT INTO app.media_cleanup (object_key, not_before)
                SELECT object_key, @now FROM added ORDER BY object_key
                ON CONFLICT (object_key) DO UPDATE SET object_key = excluded.object_key
            ), counts AS (
                SELECT (SELECT count(*) FROM candidates) AS found, (SELECT count(*) FROM added) AS added
            )
            UPDATE app.media_deletion d
            SET total_objects = d.total_objects + counts.added,
                remaining_objects = d.remaining_objects + counts.added,
                discovering = counts.found = 25
            FROM operation, counts WHERE d.id = operation.id;
            """, new { now }, cancellationToken);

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
            WITH completed AS (
                UPDATE app.media_deletion_object SET pending = false
                WHERE object_key = @key AND pending RETURNING deletion_id
            )
            UPDATE app.media_deletion d SET remaining_objects = d.remaining_objects - 1
            FROM completed c WHERE d.id = c.deletion_id;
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
