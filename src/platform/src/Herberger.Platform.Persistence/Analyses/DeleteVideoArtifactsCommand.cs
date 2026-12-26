using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Withdraws access to the artifacts and records which rows the cleanup worker must discover (FR-026).
/// </summary>
public sealed record DeleteVideoArtifactsCommand(Guid VideoId, Guid DeletionId, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<DeleteVideoArtifactsCommand>(),
            new { VideoId, DeletionId, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
