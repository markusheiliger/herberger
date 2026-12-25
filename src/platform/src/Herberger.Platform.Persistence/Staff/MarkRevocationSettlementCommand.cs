using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record MarkRevocationSettlementCommand(Guid[] ManagerIds, bool Retrying)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<MarkRevocationSettlementCommand>(), new { ManagerIds, Retrying }, session.Transaction, cancellationToken: cancellationToken));
    }
}
