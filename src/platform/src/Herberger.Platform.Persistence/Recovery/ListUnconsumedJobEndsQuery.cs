using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>The current job of every analysis whose workflow still runs although that job already ended: the workflow hasn't consumed the end yet, possibly because the Platform stopped before publishing it (FR-031).</summary>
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
