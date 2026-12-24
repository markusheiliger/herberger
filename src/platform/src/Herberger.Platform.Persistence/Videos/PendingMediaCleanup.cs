using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

public static class PendingMediaCleanup
{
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
