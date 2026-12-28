using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record RetryMediaDeletionCommand(Guid Id, DateTimeOffset NextAttemptAt)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RetryMediaDeletionCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
