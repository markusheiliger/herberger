using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Marks a deleted video's artifacts deleted while retaining their keys for the cleanup worker (FR-026).</summary>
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
