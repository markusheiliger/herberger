using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.ObjectDeletions;

/// <summary>Object keys still waiting for deletion, in key order after <paramref name="AfterKey"/>, so keys that keep failing never hide the ones behind them.</summary>
public sealed record ListPendingObjectDeletionsQuery(string? AfterKey, int Limit)
{
    public async Task<IReadOnlyList<string>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            SqlResource.For<ListPendingObjectDeletionsQuery>(),
            new { AfterKey, Limit },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }
}
