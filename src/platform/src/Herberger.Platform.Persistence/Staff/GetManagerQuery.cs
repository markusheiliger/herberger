using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Loads one Staff Manager registration.</summary>
public sealed record GetManagerQuery(Guid Id)
{
    public Task<StaffManagerRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<StaffManagerRow?>(new CommandDefinition(
            SqlResource.For<GetManagerQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
