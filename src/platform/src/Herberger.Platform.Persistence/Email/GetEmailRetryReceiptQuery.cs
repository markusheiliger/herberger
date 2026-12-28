using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Reads the current or final status of an exact administrator retry.</summary>
public sealed record GetEmailRetryReceiptQuery(Guid Id, Guid OperationId)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            SqlResource.For<GetEmailRetryReceiptQuery>(),
            new { Id, OperationId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
