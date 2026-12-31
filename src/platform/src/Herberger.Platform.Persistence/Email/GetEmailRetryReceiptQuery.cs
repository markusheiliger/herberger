using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Reads the recorded outcome of a specific retry, independently of later retries.</summary>
public sealed record GetEmailRetryReceiptQuery(Guid DeliveryId, Guid OperationId)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For<GetEmailRetryReceiptQuery>(),
            new { DeliveryId, OperationId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
