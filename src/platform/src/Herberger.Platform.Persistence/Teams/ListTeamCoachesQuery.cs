using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

public sealed record TeamCoachRow
{
    public Guid Id { get; init; }

    public string DisplayName { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public DateTimeOffset AssignedAt { get; init; }
}

/// <summary>Lists assignments for a single team, including archived teams.</summary>
public sealed record ListTeamCoachesQuery(Guid TeamId, PageRequest Page)
{
    public async Task<Page<TeamCoachRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<TeamCoachRow>(new CommandDefinition(
            SqlResource.For<ListTeamCoachesQuery>(),
            new { TeamId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, row => new KeysetCursor(row.AssignedAt, row.Id));
    }
}
