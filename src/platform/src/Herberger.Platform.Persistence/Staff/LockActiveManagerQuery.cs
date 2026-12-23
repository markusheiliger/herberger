using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Locks an active registration until the end of the claim or revocation transaction.</summary>
public sealed record LockActiveManagerQuery(Guid Id)
{
    public Task<StaffManagerRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<StaffManagerRow>(new CommandDefinition(
            SqlResource.For<LockActiveManagerQuery>(), new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
