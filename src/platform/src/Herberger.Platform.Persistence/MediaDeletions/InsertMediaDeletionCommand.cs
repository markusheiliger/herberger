using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

/// <summary>Queues cleanup in the same transaction that hides the deleted content.</summary>
public sealed record InsertMediaDeletionCommand(Guid Id, Guid? VideoId, Guid? ArtifactId, Guid RequestedBy, DateTimeOffset RequestedAt)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<InsertMediaDeletionCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
