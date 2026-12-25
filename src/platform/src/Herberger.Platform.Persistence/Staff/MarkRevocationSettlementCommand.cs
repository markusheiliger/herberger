using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record MarkRevocationSettlementCommand(Guid[] ManagerIds, bool Retrying)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE app.staff_manager SET settlement_retrying = @Retrying
            WHERE id = ANY(@ManagerIds) AND settlement_retrying <> @Retrying
            """, new { ManagerIds, Retrying }, session.Transaction, cancellationToken: cancellationToken));
    }
}
