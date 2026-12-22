using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Up to 100 open sessions with no activity since <see cref="InactiveSince"/> (research R5).</summary>
public sealed record ListAbandonedUploadSessionsQuery(DateTimeOffset InactiveSince)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ids = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<ListAbandonedUploadSessionsQuery>(),
            new { InactiveSince },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return ids.AsList();
    }
}
