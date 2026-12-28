using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record CreateMediaDeletionCommand(Guid Id, Guid? VideoId, Guid? ArtifactId, Guid RequestedBy, DateTimeOffset RequestedAt)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CreateMediaDeletionCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
