using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>
/// The ended job at each runnable workflow's persisted checkpoint, which can lag the application state.
/// Replaying its event wakes a workflow if the Platform stopped before delivering it (FR-031).
/// </summary>
public static class ListUnconsumedJobEndsQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, Guid after, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnconsumedJobEndsQuery)),
            new { after, limit },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
