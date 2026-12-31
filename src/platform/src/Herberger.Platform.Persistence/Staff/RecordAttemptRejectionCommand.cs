using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Groups one rejected request by the attempt and problem type.</summary>
public sealed record RecordAttemptRejectionCommand(Guid AttemptId, string ErrorType, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordAttemptRejectionCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
