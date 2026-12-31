using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Attaches a completed private log to its attempt, not to the analysis artifacts.</summary>
public sealed record SaveJobLogCommand(Guid AttemptId, string ObjectKey, long SizeBytes)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<SaveJobLogCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
