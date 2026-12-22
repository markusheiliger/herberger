using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Staff Manager registrations, oldest first.</summary>
public sealed record ListManagersQuery(PageRequest Page)
{
    public async Task<Page<StaffManagerRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<StaffManagerRow>(new CommandDefinition(
            SqlResource.For<ListManagersQuery>(),
            new { Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.RegisteredAt, r.Id));
    }
}
