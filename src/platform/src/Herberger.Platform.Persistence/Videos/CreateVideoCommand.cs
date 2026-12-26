using Dapper;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Stores a newly uploaded video in the <c>pending</c> state.</summary>
public sealed record CreateVideoCommand(Video Video)
{
    public static async Task<bool> AuthorizeAsync(DbSession session, Guid matchId, Guid memberId, string securityStamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return await CoachWriteAccess.LockAsync(session, memberId, securityStamp, null, matchId, cancellationToken).ConfigureAwait(false)
            && await session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
                SqlResource.For<CreateVideoCommand>("Authorize"), new { MatchId = matchId, MemberId = memberId }, session.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CreateVideoCommand>(),
            new { Video.Id, Video.MatchId, Video.UploadedBy, Video.OriginalFileName, Video.SourceKey, Video.SizeBytes, Video.CreatedAt },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
