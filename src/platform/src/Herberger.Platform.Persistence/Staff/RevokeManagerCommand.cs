using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Revokes an active registration and marks it for background settlement.</summary>
public sealed record RevokeManagerCommand(Guid Id, Guid RevokedBy, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RevokeManagerCommand>(),
            new { Id, RevokedBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
