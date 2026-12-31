using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Every video that isn't deleted, with its match and team, for administrators (FR-026).</summary>
public sealed record ListVideosQuery(PageRequest Page, Guid? MatchId = null, Guid? VideoId = null)
{
    public async Task<Page<VideoRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<VideoRow>(new CommandDefinition(
            SqlResource.For<ListVideosQuery>(),
            new { Page.AfterCreatedAt, Page.AfterId, MatchId, VideoId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
