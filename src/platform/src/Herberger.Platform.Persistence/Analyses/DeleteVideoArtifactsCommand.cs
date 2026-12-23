using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Marks a video's artifacts deleted and queues their objects and completed artifact uploads for removal (FR-026).
/// Returns the number of newly queued keys without reading them into application memory.
/// </summary>
public sealed record DeleteVideoArtifactsCommand(Guid VideoId, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<DeleteVideoArtifactsCommand>(),
            new { VideoId, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
