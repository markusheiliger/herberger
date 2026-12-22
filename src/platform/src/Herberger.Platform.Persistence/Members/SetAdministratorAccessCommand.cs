using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Grants or removes administrator access and rotates the security stamp (data-model.md Member.is_administrator,
/// Member.security_stamp, Member.version). The update is guarded: it never removes the last active
/// administrator. Returns the new version, or null when the version is stale or the guard refused.
/// </summary>
public sealed record SetAdministratorAccessCommand(Guid Id, bool IsAdministrator, string SecurityStamp, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<SetAdministratorAccessCommand>(),
            new { Id, IsAdministrator, SecurityStamp, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
