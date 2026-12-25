using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record GetEmailRetryStatusQuery(Guid DeliveryId, Guid OperationId)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For<GetEmailRetryStatusQuery>(), new { DeliveryId, OperationId }, session.Transaction, cancellationToken: cancellationToken));
    }
}
