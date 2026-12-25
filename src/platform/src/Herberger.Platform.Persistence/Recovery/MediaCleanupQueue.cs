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
        await ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(EnqueueAsync)),
            new { id, total = keys.Length, keys, now, discovering }, cancellationToken).ConfigureAwait(false);
        return new(id, keys.Length, keys.Length, false, discovering);
    }

    public static Task<MediaDeletionProgress?> GetProgressAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MediaDeletionProgress>(new CommandDefinition(
            SqlResource.For(typeof(MediaCleanupQueue), nameof(GetProgressAsync)),
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task DiscoverAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(DiscoverAsync)), new { now }, cancellationToken);

    public static async Task<IReadOnlyList<string>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            SqlResource.For(typeof(MediaCleanupQueue), nameof(TakeAsync)),
            new { now }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }

    public static Task CompleteAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(CompleteAsync)), new { key }, cancellationToken);

    public static Task DeferAsync(DbSession session, string key, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(DeferAsync)), new { key, retryAt }, cancellationToken);

    public static Task RetryAsync(DbSession session, string key, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(RetryAsync)),
            new { key, retryAt }, cancellationToken);

    public static Task LockObjectAsync(DbSession session, string key, CancellationToken cancellationToken) =>
        ExecuteAsync(session, SqlResource.For(typeof(MediaCleanupQueue), nameof(LockObjectAsync)), new { key }, cancellationToken);

    public static Task<bool> TryLockObjectAsync(DbSession session, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(MediaCleanupQueue), nameof(TryLockObjectAsync)),
            new { key }, session.Transaction, cancellationToken: cancellationToken));
    }

    private static Task<int> ExecuteAsync(DbSession session, string sql, object parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, session.Transaction, cancellationToken: cancellationToken));
    }
}
