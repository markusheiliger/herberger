using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Locks an active Staff Manager registration to serialize claim creation and revocation.</summary>
public sealed record GetActiveManagerForUpdateQuery(Guid Id)
{
    public Task<StaffManagerRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<StaffManagerRow?>(new CommandDefinition(
            SqlResource.For<GetActiveManagerForUpdateQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
