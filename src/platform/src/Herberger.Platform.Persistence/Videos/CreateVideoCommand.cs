using Dapper;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Stores a newly uploaded video in the <c>pending</c> state.</summary>
public sealed record CreateVideoCommand(Video Video)
{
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
