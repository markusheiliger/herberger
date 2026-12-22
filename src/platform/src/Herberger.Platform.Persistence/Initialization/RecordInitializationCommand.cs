using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Initialization;

/// <summary>
/// Records that every initialization step succeeded for <see cref="Version"/>. Recording the same version again
/// changes nothing (FR-036).
/// </summary>
public sealed record RecordInitializationCommand(long Version, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordInitializationCommand>(),
            new { Version, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
