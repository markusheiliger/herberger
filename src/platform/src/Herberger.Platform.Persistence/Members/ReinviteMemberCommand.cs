using Dapper;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// <c>revoked → invited</c>: clears the password and rotates the security stamp; the caller issues a new
/// invitation token and queues the email in the same transaction. Returns the new version, or null when stale.
/// </summary>
public sealed record ReinviteMemberCommand(Guid Id, Guid InvitedBy, string SecurityStamp, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await LockCoachRosterCommand.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ReinviteMemberCommand>(),
            new { Id, InvitedBy, SecurityStamp, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
