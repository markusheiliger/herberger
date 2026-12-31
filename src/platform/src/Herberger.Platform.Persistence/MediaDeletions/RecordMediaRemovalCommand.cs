using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record RecordMediaRemovalCommand(Guid Id, string ObjectKey, DateTimeOffset Now, bool Confirmed)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordMediaRemovalCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
