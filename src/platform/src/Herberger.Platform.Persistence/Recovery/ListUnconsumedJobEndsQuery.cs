using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Terminal jobs for runnable workflows. A workflow checkpoint can still be waiting on detection
/// even after the transaction creating the render job committed, so the newest job alone isn't sufficient.</summary>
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
