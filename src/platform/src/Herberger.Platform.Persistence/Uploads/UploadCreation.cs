using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Durable ownership of the object key until its upload session is committed.</summary>
public sealed record UploadCreation(Guid Id, string ObjectKey)
{
    public Task InsertAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.upload_creation (id, object_key, created_at) VALUES (@Id, @ObjectKey, @now)",
            new { Id, ObjectKey, now }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task<string?> LockAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT object_key FROM app.upload_creation WHERE id = @id FOR UPDATE SKIP LOCKED",
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static async Task<IReadOnlyList<Guid>> ListExpiredAsync(DbSession session, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ids = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM app.upload_creation WHERE created_at <= @cutoff ORDER BY cleanup_failures, created_at, id LIMIT 100",
            new { cutoff }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return ids.AsList();
    }

    public static Task RecordCleanupFailureAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "UPDATE app.upload_creation SET cleanup_failures = cleanup_failures + 1 WHERE id = @id",
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task DeleteAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM app.upload_creation WHERE id = @id", new { id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
