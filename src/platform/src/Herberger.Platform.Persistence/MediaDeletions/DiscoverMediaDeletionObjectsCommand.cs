using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record DiscoverMediaDeletionObjectsCommand(Guid Id, int Limit)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<DiscoverMediaDeletionObjectsCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
