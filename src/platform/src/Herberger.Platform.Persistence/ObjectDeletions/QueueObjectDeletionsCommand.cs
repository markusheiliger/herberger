using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.ObjectDeletions;

/// <summary>Records object keys to remove from the object store, in the transaction that deleted their owner (FR-026). Keys already queued stay as they are.</summary>
public sealed record QueueObjectDeletionsCommand(IReadOnlyCollection<string> Keys, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<QueueObjectDeletionsCommand>(),
            new { Keys = Keys.ToArray(), Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
