using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Records the unique target key before issuing the multipart initiation request.</summary>
public sealed record ReserveUploadCreationCommand(string TargetKey, DateTimeOffset CleanupAfter)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<ReserveUploadCreationCommand>(),
            new { TargetKey, CleanupAfter },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
