using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Marks every artifact of a deleted video's analyses deleted and queues its object for cleanup (FR-026).
/// </summary>
public sealed record DeleteVideoArtifactsCommand(Guid VideoId, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<DeleteVideoArtifactsCommand>(),
            new { VideoId, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
