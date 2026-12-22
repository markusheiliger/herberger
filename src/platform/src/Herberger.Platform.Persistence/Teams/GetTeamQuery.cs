using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>Loads one team, archived or not, with the IDs of the members who coach it.</summary>
public sealed record GetTeamQuery(Guid Id)
{
    public Task<TeamRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<TeamRow>(new CommandDefinition(
            SqlResource.For<GetTeamQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
