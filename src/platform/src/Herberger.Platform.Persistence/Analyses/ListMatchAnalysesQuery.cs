using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>A coach's visible analyses for a match, oldest first (FR-020, FR-033).</summary>
public sealed record ListMatchAnalysesQuery(Guid MatchId, Guid MemberId, PageRequest Page)
{
    public async Task<Page<AnalysisRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<AnalysisRow>(new CommandDefinition(
            SqlResource.For<ListMatchAnalysesQuery>(),
            new { MatchId, MemberId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
