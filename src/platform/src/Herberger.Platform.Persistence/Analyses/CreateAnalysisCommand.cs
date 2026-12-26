using Dapper;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Stores a waiting analysis of an accepted video. A null inspection state means the video isn't visible to the coach.</summary>
public sealed record CreateAnalysisCommand(Guid Id, Guid VideoId, Guid RequestedBy, string SecurityStamp, DateTimeOffset Now)
{
    public async Task<(bool Created, string? InspectionState)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var matchId = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<CreateAnalysisCommand>("Match"), new { VideoId }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (matchId is null || !await CoachWriteAccess.LockAsync(session, RequestedBy, SecurityStamp, null, matchId, cancellationToken).ConfigureAwait(false))
        {
            return (false, null);
        }

        return await session.Connection.QuerySingleAsync<(bool Created, string? InspectionState)>(new CommandDefinition(
            SqlResource.For<CreateAnalysisCommand>(),
            new { Id, VideoId, MatchId = matchId, RequestedBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
