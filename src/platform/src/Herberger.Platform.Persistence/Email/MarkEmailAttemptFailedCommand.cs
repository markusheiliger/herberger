using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// Records a failed send. With a <see cref="NextAttemptAt"/> the email stays queued for an automatic retry;
/// without one it becomes <c>failed</c> and is shown to administrators (research R11).
/// </summary>
public sealed record MarkEmailAttemptFailedCommand(Guid Id, DateTimeOffset? SendingUntil, string Error, DateTimeOffset? NextAttemptAt)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<MarkEmailAttemptFailedCommand>(),
            new { Id, SendingUntil, Error, NextAttemptAt },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
