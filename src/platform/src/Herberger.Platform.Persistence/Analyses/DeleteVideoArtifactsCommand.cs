using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Marks every artifact of a deleted video's analyses deleted and returns the keys to clean up (FR-026).
/// </summary>
public sealed record DeleteVideoArtifactsCommand(Guid VideoId, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<string>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            SqlResource.For<DeleteVideoArtifactsCommand>(),
            new { VideoId, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }
}
