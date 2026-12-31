using Dapper;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>Pages the team's coaches by invitation time, excluding members whose access was revoked.</summary>
public sealed record ListTeamCoachesQuery(Guid TeamId, PageRequest Page)
{
    public async Task<Page<MemberRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<MemberRow>(new CommandDefinition(
            SqlResource.For<ListTeamCoachesQuery>(),
            new { TeamId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, row => new KeysetCursor(row.InvitedAt, row.Id));
    }
}
