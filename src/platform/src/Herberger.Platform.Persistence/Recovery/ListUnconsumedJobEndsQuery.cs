using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>A page of terminal current jobs whose analysis workflow still runs and may not have received the event (FR-027, FR-031).</summary>
public sealed record ListUnconsumedJobEndsQuery(Guid? After, int Limit)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<ListUnconsumedJobEndsQuery>(),
            new { After, Limit },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
