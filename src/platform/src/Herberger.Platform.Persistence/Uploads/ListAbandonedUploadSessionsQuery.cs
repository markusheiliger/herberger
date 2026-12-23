using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Stale open or cleanup-pending sessions, paged by ID because cleanup can change their last activity time.</summary>
public sealed record ListAbandonedUploadSessionsQuery(DateTimeOffset InactiveSince, int Limit, Guid? AfterId)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ids = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<ListAbandonedUploadSessionsQuery>(),
            new { InactiveSince, Limit, AfterId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return ids.AsList();
    }
}
