using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Lists teams. Without <see cref="AssignedMemberId"/> it returns every team (Management); with it, only the
/// non-archived teams that member is assigned to, whatever their administrator access (Client, FR-004).
/// </summary>
public sealed record ListTeamsQuery(Guid? AssignedMemberId, PageRequest Page)
{
    public async Task<Page<TeamRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<TeamRow>(new CommandDefinition(
            SqlResource.For<ListTeamsQuery>(),
            new { AssignedMemberId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
