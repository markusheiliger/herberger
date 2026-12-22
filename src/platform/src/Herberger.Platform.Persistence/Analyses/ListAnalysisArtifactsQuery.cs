using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>The artifacts of these analyses that weren't deleted.</summary>
public sealed record ListAnalysisArtifactsQuery(Guid[] AnalysisIds)
{
    public async Task<IReadOnlyList<ArtifactRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<ArtifactRow>(new CommandDefinition(
            SqlResource.For<ListAnalysisArtifactsQuery>(),
            new { AnalysisIds },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
