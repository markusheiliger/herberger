using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.AccessDenials;

/// <summary>Lists retained Access Denial entries, oldest first, for administrators (FR-005).</summary>
public sealed record ListAccessDenialsQuery(PageRequest Page, DateTimeOffset Cutoff)
{
    public async Task<Page<AccessDenialRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<AccessDenialRow>(new CommandDefinition(
            SqlResource.For<ListAccessDenialsQuery>(),
            new { Cutoff, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.OccurredAt, r.Id));
    }
}
