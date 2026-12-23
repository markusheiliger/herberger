using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Locks the video and open attempt, in that order, so artifact completion is serialized with deletion and withdrawal.</summary>
public sealed record LockArtifactUploadOwnerQuery(Guid AttemptId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<LockArtifactUploadOwnerQuery>(),
            new { AttemptId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
