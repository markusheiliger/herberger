using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Finds the active registration with this secret hash and records that it was seen, on every request (research R3).</summary>
public sealed record AuthenticateManagerCommand(byte[] SecretHash, DateTimeOffset Now)
{
    public Task<StaffManagerRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<StaffManagerRow?>(new CommandDefinition(
            SqlResource.For<AuthenticateManagerCommand>(),
            new { SecretHash, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
