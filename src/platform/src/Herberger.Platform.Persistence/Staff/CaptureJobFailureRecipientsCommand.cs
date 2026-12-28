using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record CaptureJobFailureRecipientsCommand(Guid JobId, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CaptureJobFailureRecipientsCommand>(), new { JobId, Now }, session.Transaction, cancellationToken: cancellationToken));
    }
}
