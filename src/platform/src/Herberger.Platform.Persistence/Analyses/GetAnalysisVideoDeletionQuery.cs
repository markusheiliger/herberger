using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Checks whether the video is deleted and holds share locks on the video, match and team until the transaction
/// commits. This serializes job settlement with deletion and archival without treating archived media as deleted
/// (FR-026).
/// </summary>
public sealed record GetAnalysisVideoDeletionQuery(Guid AnalysisId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var transaction = session.Transaction ?? throw new InvalidOperationException("Locking an analysis source requires a transaction.");
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<GetAnalysisVideoDeletionQuery>(),
            new { AnalysisId },
            transaction,
            cancellationToken: cancellationToken));
    }
}
