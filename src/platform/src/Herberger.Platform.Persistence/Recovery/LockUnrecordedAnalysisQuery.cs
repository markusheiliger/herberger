using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Locks an analysis that has no recorded workflow until the current transaction ends.</summary>
public sealed record LockUnrecordedAnalysisQuery(Guid AnalysisId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<LockUnrecordedAnalysisQuery>(),
            new { AnalysisId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
