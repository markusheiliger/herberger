using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

public static class UploadCleanupQueue
{
    public const int BatchSize = 20;

    /// <summary>Moves abandoned completed Staff uploads to the existing durable storage cleanup queue.</summary>
    public static Task QueueUnusedArtifactsAsync(DbSession session, DateTimeOffset now, DateTimeOffset checkAgainAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(UploadCleanupQueue), nameof(QueueUnusedArtifactsAsync)),
            new { now, checkAgainAt, BatchSize }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static async Task<IReadOnlyList<ClosedUpload>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<ClosedUpload>(new CommandDefinition(
            SqlResource.For(typeof(UploadCleanupQueue), nameof(TakeAsync)),
            new { now, BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task RescheduleAsync(DbSession session, Guid id, DateTimeOffset? dueAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(UploadCleanupQueue), nameof(RescheduleAsync)),
            new { id, dueAt }, session.Transaction, cancellationToken: cancellationToken));
    }

    public sealed record ClosedUpload(Guid Id, string TargetKey, string S3UploadId);
}
