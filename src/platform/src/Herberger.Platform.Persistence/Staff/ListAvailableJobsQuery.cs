using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Jobs that can be claimed, oldest first, optionally limited to what a Manager can run (FR-028a).</summary>
public sealed record ListAvailableJobsQuery(string? Kind, decimal? MaxCpuCores, int? MaxMemoryMib, bool? GpuAvailable, PageRequest Page)
{
    public async Task<Page<JobRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<JobRow>(new CommandDefinition(
            SqlResource.For<ListAvailableJobsQuery>(),
            new { Kind, MaxCpuCores, MaxMemoryMib, GpuAvailable, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
