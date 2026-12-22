using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>The job attempts one Manager claimed, oldest first.</summary>
public sealed record ListManagerAttemptsQuery(Guid ManagerId, PageRequest Page)
{
    public async Task<Page<JobAttemptRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<JobAttemptRow>(new CommandDefinition(
            SqlResource.For<ListManagerAttemptsQuery>(),
            new { ManagerId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.ClaimedAt, r.Id));
    }
}
