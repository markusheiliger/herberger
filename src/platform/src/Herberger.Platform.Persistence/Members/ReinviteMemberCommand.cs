using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// <c>revoked → invited</c>: clears the password and rotates the security stamp; the caller issues a new
/// invitation token and queues the email in the same transaction. Returns the new version, or null when stale.
/// </summary>
public sealed record ReinviteMemberCommand(Guid Id, Guid InvitedBy, string SecurityStamp, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ReinviteMemberCommand>(),
            new { Id, InvitedBy, SecurityStamp, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
