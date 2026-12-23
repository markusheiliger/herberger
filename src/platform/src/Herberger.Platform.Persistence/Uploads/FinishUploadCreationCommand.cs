using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Claims the reservation for session creation; rollback leaves it available for recovery.</summary>
public sealed record FinishUploadCreationCommand(string TargetKey)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<FinishUploadCreationCommand>(),
            new { TargetKey },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
