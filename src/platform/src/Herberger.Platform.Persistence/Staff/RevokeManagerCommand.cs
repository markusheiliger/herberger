using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Revokes access and schedules background settlement of open attempts.</summary>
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
