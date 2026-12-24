using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Finds committed video uploads that still need a persisted intake workflow.</summary>
public static class ListUnstartedIntakesQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, string workflow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ids = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnstartedIntakesQuery)), new { workflow }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return ids.AsList();
    }
}
