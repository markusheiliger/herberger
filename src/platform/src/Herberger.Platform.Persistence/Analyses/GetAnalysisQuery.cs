using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Loads one analysis with its video, match and team; with a member, only when they coach the team and neither team nor match is archived.</summary>
public sealed record GetAnalysisQuery(Guid Id, Guid? MemberId)
{
    public Task<AnalysisRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<AnalysisRow?>(new CommandDefinition(
            SqlResource.For<GetAnalysisQuery>(),
            new { Id, MemberId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
