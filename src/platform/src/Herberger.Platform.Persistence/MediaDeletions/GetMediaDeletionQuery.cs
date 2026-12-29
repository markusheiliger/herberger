using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record GetMediaDeletionQuery(Guid? Id = null, Guid? VideoId = null, Guid? ArtifactId = null)
{
    public Task<MediaDeletionProgress?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MediaDeletionProgress>(new CommandDefinition(
            SqlResource.For<GetMediaDeletionQuery>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
