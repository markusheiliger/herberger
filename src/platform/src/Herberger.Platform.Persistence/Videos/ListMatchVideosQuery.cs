using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>A match's videos that aren't deleted, oldest first.</summary>
public sealed record ListMatchVideosQuery(Guid MatchId, Guid MemberId, PageRequest Page)
{
    public async Task<Page<VideoRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<VideoRow>(new CommandDefinition(
            SqlResource.For<ListMatchVideosQuery>(),
            new { MatchId, MemberId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
