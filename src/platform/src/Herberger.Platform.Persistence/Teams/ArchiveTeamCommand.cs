using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Archives an active team, which hides it from coaches (data-model.md Team.archived_at, FR-026). Returns the
/// new version, or null when the version is stale or the team is already archived.
/// </summary>
public sealed record ArchiveTeamCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveTeamCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
