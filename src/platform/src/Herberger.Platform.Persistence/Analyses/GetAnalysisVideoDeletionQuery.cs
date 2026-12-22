using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Whether the video of an analysis is deleted, holding a share lock on the video row. Storing a result in the same
/// transaction therefore either sees the deletion, or makes a concurrent deletion wait and then find the result
/// (FR-026).
/// </summary>
public sealed record GetAnalysisVideoDeletionQuery(Guid AnalysisId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<GetAnalysisVideoDeletionQuery>(),
            new { AnalysisId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
