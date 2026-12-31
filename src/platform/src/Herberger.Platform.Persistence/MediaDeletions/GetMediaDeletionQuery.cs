using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

/// <summary>Public progress fields, without object keys.</summary>
public sealed record MediaDeletionStatus(Guid Id, string Status, bool Discovering, int TotalObjects, int RemainingObjects);

public sealed record GetMediaDeletionQuery(Guid Id)
{
    public Task<MediaDeletionStatus?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MediaDeletionStatus>(new CommandDefinition(
            SqlResource.For<GetMediaDeletionQuery>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
