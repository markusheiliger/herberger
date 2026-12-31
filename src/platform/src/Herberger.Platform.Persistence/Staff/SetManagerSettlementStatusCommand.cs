using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Records a retry or completes settlement once no open attempts remain.</summary>
public sealed record SetManagerSettlementStatusCommand(Guid Id, string Status)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<SetManagerSettlementStatusCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
