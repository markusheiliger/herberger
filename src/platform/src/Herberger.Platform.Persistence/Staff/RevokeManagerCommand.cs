using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Revokes an active registration immediately; its open attempts are settled by the maintenance sweep.</summary>
public sealed record RevokeManagerCommand(Guid Id, Guid RevokedBy, DateTimeOffset Now)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RevokeManagerCommand>(),
            new { Id, RevokedBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
    }

}
