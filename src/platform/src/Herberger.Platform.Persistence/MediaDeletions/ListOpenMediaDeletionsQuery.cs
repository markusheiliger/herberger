using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record OpenMediaDeletion(Guid Id, DateTimeOffset RequestedAt, bool Discovering);

public sealed record ListOpenMediaDeletionsQuery(OpenMediaDeletion? After, int Limit)
{
    public async Task<IReadOnlyList<OpenMediaDeletion>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<OpenMediaDeletion>(new CommandDefinition(
            SqlResource.For<ListOpenMediaDeletionsQuery>(), new { AfterId = After?.Id, AfterTime = After?.RequestedAt, Limit },
            session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
