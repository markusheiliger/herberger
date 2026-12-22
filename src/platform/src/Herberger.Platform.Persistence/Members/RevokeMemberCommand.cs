using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// <c>invited → revoked</c> or <c>active → revoked</c>: rotates the security stamp so the member's next request
/// is rejected, and voids unused invitation and recovery tokens (data-model.md Member.status). Guarded so the
/// last active administrator is never revoked. Returns the new version, or null when stale or refused.
/// </summary>
public sealed record RevokeMemberCommand(Guid Id, string SecurityStamp, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<RevokeMemberCommand>(),
            new { Id, SecurityStamp, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
