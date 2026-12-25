using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>
/// The ended current job of each runnable workflow. Rendering follows detection regardless of creation timestamps.
/// Replaying its event wakes a workflow if the Platform stopped before delivering it (FR-031).
/// </summary>
public static class ListUnconsumedJobEndsQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnconsumedJobEndsQuery)),
            null,
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
