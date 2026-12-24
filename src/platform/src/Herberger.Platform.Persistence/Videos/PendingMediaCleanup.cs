using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

public static class PendingMediaCleanup
{
    public static async Task TrackDeletionAsync(DbSession session, Guid id, string[] keys, CancellationToken cancellationToken)
    {
        await EnqueueAsync(session, keys, cancellationToken).ConfigureAwait(false);
        await session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.media_deletion (id, object_keys) VALUES (@id, @keys)",
            new { id, keys }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public static Task<bool?> IsDeletionCompleteAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
            """
            SELECT NOT EXISTS (
                SELECT 1 FROM unnest(deletion.object_keys) AS key(object_key)
                JOIN app.media_cleanup pending USING (object_key)
            )
            FROM app.media_deletion deletion WHERE deletion.id = @id
            """,
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task EnqueueAsync(DbSession session, string[] keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.media_cleanup (object_key) SELECT unnest(@keys) ON CONFLICT DO NOTHING",
            new { keys }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static async Task<IReadOnlyList<string>> ListAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<string>(new CommandDefinition(
            "SELECT object_key FROM app.media_cleanup ORDER BY attempts, object_key LIMIT 100",
            cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
    }

    public static Task RecordAttemptAsync(DbSession session, string key, bool succeeded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            succeeded ? "DELETE FROM app.media_cleanup WHERE object_key = @key"
                : "UPDATE app.media_cleanup SET attempts = attempts + 1 WHERE object_key = @key",
            new { key }, session.Transaction, cancellationToken: cancellationToken));
    }
}
