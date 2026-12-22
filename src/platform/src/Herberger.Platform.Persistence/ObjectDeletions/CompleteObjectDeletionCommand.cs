using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.ObjectDeletions;

/// <summary>Removes a key from the queue once its object is gone from the object store.</summary>
public sealed record CompleteObjectDeletionCommand(string Key)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CompleteObjectDeletionCommand>(),
            new { Key },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
