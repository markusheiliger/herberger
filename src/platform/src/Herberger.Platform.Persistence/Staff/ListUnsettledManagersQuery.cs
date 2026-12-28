using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public static class ListUnsettledManagersQuery
{
    public static async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For(typeof(ListUnsettledManagersQuery)), transaction: session.Transaction, cancellationToken: cancellationToken))
            .ConfigureAwait(false)).AsList();
    }
}
