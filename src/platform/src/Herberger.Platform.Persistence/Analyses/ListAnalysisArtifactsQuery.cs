using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>The live artifacts for one analysis page, at most one per supported kind per analysis.</summary>
public sealed record ListAnalysisArtifactsQuery(Guid[] AnalysisIds)
{
    public async Task<IReadOnlyList<ArtifactRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(AnalysisIds.Length, PageRequest.MaximumLimit);
        var rows = await session.Connection.QueryAsync<ArtifactRow>(new CommandDefinition(
            SqlResource.For<ListAnalysisArtifactsQuery>(),
            new { AnalysisIds },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
