using Dapper;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record SettleRevokedManagerAttemptsCommand(Guid ManagerId, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<EndedAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<EndedAttempt>(new CommandDefinition(
            SqlResource.For<SettleRevokedManagerAttemptsCommand>(), new { ManagerId, Now, Reason = JobAttempt.RevokedReason },
            session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
    }
}
