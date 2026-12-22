using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Renames an active team (data-model.md Team.name, Team.version). Returns whether the name is taken by another
/// active team, and the new version (null when the version is stale, the team is archived or the name is taken).
/// </summary>
public sealed record RenameTeamCommand(Guid Id, string Name, int ExpectedVersion)
{
    public Task<(bool NameTaken, int? Version)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<(bool NameTaken, int? Version)>(new CommandDefinition(
            SqlResource.For<RenameTeamCommand>(),
            new { Id, Name, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
