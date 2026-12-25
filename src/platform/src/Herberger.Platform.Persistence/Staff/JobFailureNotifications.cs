using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public static class JobFailureNotifications
{
    public const int BatchSize = 100;

    public static Task EnqueueAsync(DbSession session, Guid jobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO app.job_failure_notification (job_id) VALUES (@JobId)",
            new { JobId = jobId }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task<PendingFailure?> TakeAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<PendingFailure>(new CommandDefinition(
            """
            SELECT job_id, after_member_id FROM app.job_failure_notification
            ORDER BY job_id LIMIT 1 FOR UPDATE SKIP LOCKED
            """,
            transaction: session.Transaction, cancellationToken: cancellationToken));
    }

    public static async Task<IReadOnlyList<Recipient>> ListRecipientsAsync(DbSession session, PendingFailure failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(failure);
        var rows = await session.Connection.QueryAsync<Recipient>(new CommandDefinition(
            """
            SELECT id, email::text AS email FROM app.member
            WHERE is_administrator AND status = 'active' AND notification_emails_enabled
              AND (@AfterMemberId::uuid IS NULL OR id > @AfterMemberId)
            ORDER BY id LIMIT @BatchSize
            """,
            new { failure.AfterMemberId, BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task AdvanceAsync(DbSession session, Guid jobId, Guid? afterMemberId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            afterMemberId is null
                ? "DELETE FROM app.job_failure_notification WHERE job_id = @JobId"
                : "UPDATE app.job_failure_notification SET after_member_id = @AfterMemberId WHERE job_id = @JobId",
            new { JobId = jobId, AfterMemberId = afterMemberId }, session.Transaction, cancellationToken: cancellationToken));
    }

    public sealed record PendingFailure(Guid JobId, Guid? AfterMemberId);

    public sealed record Recipient(Guid Id, string Email);
}
