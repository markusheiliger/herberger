using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

public static class UploadCleanupQueue
{
    public const int BatchSize = 20;

    public static async Task<IReadOnlyList<ClosedUpload>> TakeAsync(DbSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<ClosedUpload>(new CommandDefinition(
            """
            SELECT id, target_key, s3_upload_id FROM app.upload_session
            WHERE status = 'aborted' AND cleanup_due_at <= @now
            ORDER BY cleanup_due_at, id LIMIT @BatchSize FOR UPDATE SKIP LOCKED
            """,
            new { now, BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task RescheduleAsync(DbSession session, Guid id, DateTimeOffset? dueAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "UPDATE app.upload_session SET cleanup_due_at = @dueAt WHERE id = @id AND status = 'aborted'",
            new { id, dueAt }, session.Transaction, cancellationToken: cancellationToken));
    }

    public sealed record ClosedUpload(Guid Id, string TargetKey, string S3UploadId);
}
