using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Finds one bounded page of registrations with outstanding background settlement.</summary>
public sealed record ListUnsettledManagersQuery(Guid AfterId)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<ListUnsettledManagersQuery>(), this, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
    }
}
