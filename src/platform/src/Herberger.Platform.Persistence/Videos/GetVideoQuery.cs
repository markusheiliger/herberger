using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Loads one video that isn't deleted. With <see cref="VisibleToMemberId"/> it returns the video only when that member may reach it: assigned to the team, and neither the team nor the match archived.</summary>
public sealed record GetVideoQuery(Guid Id, Guid? VisibleToMemberId)
{
    public Task<VideoRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<VideoRow>(new CommandDefinition(
            SqlResource.For<GetVideoQuery>(),
            new { Id, VisibleToMemberId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
