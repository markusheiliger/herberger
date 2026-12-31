using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Records an upload lifecycle event in the same transaction as the upload change.</summary>
public sealed record RecordAttemptEventCommand(Guid AttemptId, string Kind, DateTimeOffset Now, string UploadKind, long SizeBytes)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordAttemptEventCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
