using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Marks every artifact of a deleted video's analyses deleted (FR-026). Returns their object keys and those of
/// completed artifact uploads, which can exist before a job reports its outcome or the workflow links the artifact.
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
