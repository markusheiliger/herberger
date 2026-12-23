using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Consumes a bounded batch of revoked attempts in the same transaction that settles their jobs.</summary>
public sealed record TakeRevokedAttemptsCommand(int Limit)
{
    public async Task<IReadOnlyList<EndedAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<EndedAttempt>(new CommandDefinition(
            SqlResource.For<TakeRevokedAttemptsCommand>(), new { Limit }, session.Transaction, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
        return rows.AsList();
    }
}
