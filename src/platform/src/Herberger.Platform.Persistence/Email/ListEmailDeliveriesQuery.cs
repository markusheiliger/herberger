using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Lists email deliveries, optionally only those with one status, for administrators (FR-038a).</summary>
public sealed record ListEmailDeliveriesQuery(string? Status, PageRequest Page, Guid? DeliveryId = null)
{
    public async Task<Page<EmailDeliveryRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<ListEmailDeliveriesQuery>(),
            new { Status, DeliveryId, Page.AfterCreatedAt, Page.AfterId, Limit = Page.FetchCount },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return KeysetPage.Create(rows.AsList(), Page, r => new KeysetCursor(r.CreatedAt, r.Id));
    }
}
