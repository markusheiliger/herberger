using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record ListMediaDeletionObjectsQuery(Guid Id, int Limit)
{
    public async Task<IReadOnlyList<string>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<string>(new CommandDefinition(
            SqlResource.For<ListMediaDeletionObjectsQuery>(), this, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
