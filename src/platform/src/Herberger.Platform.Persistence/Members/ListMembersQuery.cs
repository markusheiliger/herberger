using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Lists members, ordered by invitation, optionally excluding revoked members (FR-008).</summary>
public sealed record ListMembersQuery(PageRequest Page, bool EligibleForCoaching = false)
{
    public async Task<Page<MemberRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<MemberRow>(new CommandDefinition(
            SqlResource.For<ListMembersQuery>(),
            new { EligibleForCoaching, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.InvitedAt, r.Id));
    }
}
