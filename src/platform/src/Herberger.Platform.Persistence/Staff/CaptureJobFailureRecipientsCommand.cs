using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Captures opted-in active administrators in the transaction that finally fails the job.</summary>
public sealed record CaptureJobFailureRecipientsCommand(Guid JobId, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CaptureJobFailureRecipientsCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
