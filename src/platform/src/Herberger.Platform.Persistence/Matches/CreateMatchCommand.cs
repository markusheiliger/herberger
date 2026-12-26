using Dapper;
using Herberger.Platform.Domain.Matches;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Stores a new match.</summary>
public sealed record CreateMatchCommand(Match Match, string SecurityStamp)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Check the roster in a new statement after obtaining the team lock.
        return await CoachWriteAccess.LockAsync(session, Match.CreatedBy, SecurityStamp, Match.TeamId, null, cancellationToken).ConfigureAwait(false)
            && await session.Connection.ExecuteAsync(new CommandDefinition(
                SqlResource.For<CreateMatchCommand>(),
                new { Match.Id, Match.TeamId, Match.Title, Match.KickoffAt, Match.Notes, Match.CreatedBy, Match.CreatedAt },
                session.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
    }
}
