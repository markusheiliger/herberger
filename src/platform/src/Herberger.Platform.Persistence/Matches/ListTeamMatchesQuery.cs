using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>A team's matches that aren't archived, oldest first (FR-021, FR-026).</summary>
public sealed record ListTeamMatchesQuery(Guid TeamId, Guid MemberId, PageRequest Page)
{
    public async Task<Page<MatchRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<MatchRow>(new CommandDefinition(
            SqlResource.For<ListTeamMatchesQuery>(),
            new { TeamId, MemberId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
