using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record LockJobAttemptQuery(Guid Id)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int>(new CommandDefinition(
            "SELECT 1 FROM app.job_attempt WHERE id = @Id FOR UPDATE",
            new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
