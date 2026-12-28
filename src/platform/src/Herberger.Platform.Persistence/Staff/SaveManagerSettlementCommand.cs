using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record SaveManagerSettlementCommand(Guid ManagerId, bool Failed)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<SaveManagerSettlementCommand>(), new { ManagerId, Failed }, session.Transaction, cancellationToken: cancellationToken));
    }
}
