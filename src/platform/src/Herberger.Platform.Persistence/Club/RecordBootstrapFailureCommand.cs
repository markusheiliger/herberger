using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

public sealed record RecordBootstrapFailureCommand(long TargetVersion, string Step)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO app.initialization (singleton, version, failed_step) VALUES (true, NULL, @Step)
            ON CONFLICT (singleton) DO UPDATE SET failed_step = EXCLUDED.failed_step
            WHERE app.initialization.version IS NULL OR app.initialization.version < @TargetVersion
            """,
            new { TargetVersion, Step }, session.Transaction, cancellationToken: cancellationToken));
    }
}
