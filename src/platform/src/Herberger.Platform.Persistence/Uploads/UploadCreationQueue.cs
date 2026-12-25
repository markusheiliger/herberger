using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Tracks multipart initiation until it is committed or reconciled.</summary>
public static class UploadCreationQueue
{
    public static Task AddAsync(DbSession session, string key, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.upload_creation (target_key, cleanup_due_at) VALUES (@key, @dueAt)",
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));

    public static Task EnsureAsync(DbSession session, string key, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.upload_creation (target_key, cleanup_due_at) VALUES (@key, @dueAt) ON CONFLICT DO NOTHING",
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));

    public static Task<string?> LockAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT target_key FROM app.upload_creation WHERE target_key = @key FOR UPDATE",
            new { key }, session.Transaction, cancellationToken: cancellationToken));

    public static async Task<IReadOnlyList<string>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            """
            SELECT target_key FROM app.upload_creation
            WHERE cleanup_due_at <= @now
            ORDER BY cleanup_due_at, target_key
            LIMIT @BatchSize FOR UPDATE SKIP LOCKED
            """,
            new { now, UploadCleanupQueue.BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }

    public static Task RescheduleAsync(DbSession session, string key, DateTimeOffset? dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            dueAt is null ? "DELETE FROM app.upload_creation WHERE target_key = @key"
                : "UPDATE app.upload_creation SET cleanup_due_at = @dueAt WHERE target_key = @key",
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));
}
