using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>One page of unfinished analyses without a recorded workflow.</summary>
public static class ListUnstartedAnalysesQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, Guid after, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnstartedAnalysesQuery)),
            new { after, limit },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

}
