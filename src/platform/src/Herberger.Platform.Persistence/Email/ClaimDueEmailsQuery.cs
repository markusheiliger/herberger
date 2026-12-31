using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// Locks the next due delivery until the caller marks it sending in the same transaction.
/// </summary>
public sealed record ClaimDueEmailsQuery(DateTimeOffset Now)
{
    public Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<ClaimDueEmailsQuery>(),
            new { Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
