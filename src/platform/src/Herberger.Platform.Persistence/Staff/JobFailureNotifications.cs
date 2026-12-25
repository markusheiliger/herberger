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
            SqlResource.For(typeof(JobFailureNotifications), nameof(EnqueueAsync)),
            new { JobId = jobId }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task<PendingFailure?> TakeAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<PendingFailure>(new CommandDefinition(
            SqlResource.For(typeof(JobFailureNotifications), nameof(TakeAsync)),
            transaction: session.Transaction, cancellationToken: cancellationToken));
    }

    public static async Task<IReadOnlyList<Recipient>> ListRecipientsAsync(DbSession session, PendingFailure failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(failure);
        var rows = await session.Connection.QueryAsync<Recipient>(new CommandDefinition(
            SqlResource.For(typeof(JobFailureNotifications), nameof(ListRecipientsAsync)),
            new { failure.AfterMemberId, BatchSize }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public static Task AdvanceAsync(DbSession session, Guid jobId, Guid? afterMemberId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            afterMemberId is null
                ? SqlResource.For(typeof(JobFailureNotifications), "Complete")
                : SqlResource.For(typeof(JobFailureNotifications), "AdvanceCursor"),
            new { JobId = jobId, AfterMemberId = afterMemberId }, session.Transaction, cancellationToken: cancellationToken));
    }

    public sealed record PendingFailure(Guid JobId, Guid? AfterMemberId);

    public sealed record Recipient(Guid Id, string Email);
}
