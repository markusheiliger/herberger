using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Pages through videos that aren't deleted, optionally restricted to one match (FR-026).</summary>
public sealed record ListVideosQuery(PageRequest Page, Guid? MatchId)
{
    public async Task<Page<VideoRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<VideoRow>(new CommandDefinition(
            SqlResource.For<ListVideosQuery>(),
            new { MatchId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
