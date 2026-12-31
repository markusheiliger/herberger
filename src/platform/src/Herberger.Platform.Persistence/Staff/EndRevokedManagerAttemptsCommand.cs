using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Ends one bounded batch of a revoked Manager's open attempts.</summary>
public sealed record EndRevokedManagerAttemptsCommand(Guid Id, DateTimeOffset Now, string Reason)
{
    public async Task<IReadOnlyList<EndedAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<EndedAttempt>(new CommandDefinition(
            SqlResource.For<EndRevokedManagerAttemptsCommand>(), this, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
    }
}
