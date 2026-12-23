using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>Loads one team, archived or not, optionally checking one member's assignment.</summary>
public sealed record GetTeamQuery(Guid Id, Guid? MemberId = null)
{
    public Task<TeamRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<TeamRow>(new CommandDefinition(
            SqlResource.For<GetTeamQuery>(),
            new { Id, MemberId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
