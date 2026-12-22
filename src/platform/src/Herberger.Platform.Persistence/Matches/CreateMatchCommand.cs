using Dapper;
using Herberger.Platform.Domain.Matches;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Stores a new match.</summary>
public sealed record CreateMatchCommand(Match Match)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CreateMatchCommand>(),
            new { Match.Id, Match.TeamId, Match.Title, Match.KickoffAt, Match.Notes, Match.CreatedBy, Match.CreatedAt },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
