using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>The club's analyses, newest last, optionally in one stage, for administrators (FR-011, FR-033).</summary>
public sealed record ListAnalysesByStageQuery(string? Stage, PageRequest Page)
{
    public async Task<Page<AnalysisRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<AnalysisRow>(new CommandDefinition(
            SqlResource.For<ListAnalysesByStageQuery>(),
            new { Stage, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
