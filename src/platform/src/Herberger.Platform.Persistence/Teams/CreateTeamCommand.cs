using Dapper;
using Herberger.Platform.Domain.Teams;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Stores a new team (data-model.md Team.name). Returns false when an active team already has the name; names
/// compare case-insensitively.
/// </summary>
public sealed record CreateTeamCommand(Team Team)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var id = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<CreateTeamCommand>(),
            new { Team.Id, Team.Name, Team.CreatedAt },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return id is not null;
    }
}
