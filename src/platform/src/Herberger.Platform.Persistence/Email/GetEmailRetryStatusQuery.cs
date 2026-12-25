using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record GetEmailRetryStatusQuery(Guid DeliveryId, Guid OperationId)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """
            SELECT CASE WHEN r.superseded THEN 'failed' ELSE d.status END
            FROM app.email_retry r JOIN app.email_delivery d ON d.id = r.delivery_id
            WHERE r.delivery_id = @DeliveryId AND r.id = @OperationId
            """, new { DeliveryId, OperationId }, session.Transaction, cancellationToken: cancellationToken));
    }
}
