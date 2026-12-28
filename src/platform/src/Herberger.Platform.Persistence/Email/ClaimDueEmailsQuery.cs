using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// Locks the next due email so the caller can persist its sending lease in the same transaction.
/// </summary>
public sealed record ClaimDueEmailsQuery(DateTimeOffset Now)
{
    public Task<EmailDeliveryRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<ClaimDueEmailsQuery>(),
            new { Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
