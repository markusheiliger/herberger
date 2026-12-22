using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Stores a new, active Staff Manager registration with the hash of its secret (research R3).</summary>
public sealed record RegisterManagerCommand(Guid Id, string DisplayName, string ContactEmail, byte[] SecretHash, Guid RegisteredBy, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RegisterManagerCommand>(),
            new { Id, DisplayName, ContactEmail, SecretHash, RegisteredBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
