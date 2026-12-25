using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Tracks multipart initiation until it is committed or reconciled.</summary>
public static class UploadCreationQueue
{
    public static Task AddAsync(DbSession session, string key, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(UploadCreationQueue), nameof(AddAsync)),
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));

    public static Task EnsureAsync(DbSession session, string key, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(UploadCreationQueue), nameof(EnsureAsync)),
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));

    public static Task<string?> LockAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For(typeof(UploadCreationQueue), nameof(LockAsync)),
            new { key }, session.Transaction, cancellationToken: cancellationToken));

    public static async Task<IReadOnlyList<string>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            SqlResource.For(typeof(UploadCreationQueue), nameof(TakeAsync)),
            new { now, UploadCleanupQueue.BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }

    public static Task RescheduleAsync(DbSession session, string key, DateTimeOffset? dueAt, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            dueAt is null
                ? SqlResource.For(typeof(UploadCreationQueue), "Remove")
                : SqlResource.For(typeof(UploadCreationQueue), "Reschedule"),
            new { key, dueAt }, session.Transaction, cancellationToken: cancellationToken));
}
