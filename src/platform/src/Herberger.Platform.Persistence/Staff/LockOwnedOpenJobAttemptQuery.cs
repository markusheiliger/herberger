using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Locks a Manager's own open attempt before evaluating its claim deadline.</summary>
public sealed record LockOwnedOpenJobAttemptQuery(Guid AttemptId, Guid ManagerId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<LockOwnedOpenJobAttemptQuery>(),
            new { AttemptId, ManagerId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
