using Dapper;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Saves <c>invited → active</c>: the password hash, a new security stamp and the activation time. Returns false
/// when the member is no longer invited.
/// </summary>
public sealed record ActivateMemberCommand(Member Member)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var affected = await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<ActivateMemberCommand>(),
            new { Member.Id, Member.PasswordHash, Member.SecurityStamp, Member.ActivatedAt },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected == 1;
    }
}
