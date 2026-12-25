using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

public sealed record RecordBootstrapFailureCommand(long TargetVersion, string Step)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordBootstrapFailureCommand>(),
            new { TargetVersion, Step }, session.Transaction, cancellationToken: cancellationToken));
    }
}
