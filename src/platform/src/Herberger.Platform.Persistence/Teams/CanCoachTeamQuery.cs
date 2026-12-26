using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

public sealed record CanCoachTeamQuery(Guid TeamId, Guid MemberId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<CanCoachTeamQuery>(), new { TeamId, MemberId }, session.Transaction, cancellationToken: cancellationToken));
    }
}
