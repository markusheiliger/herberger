using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Initialization;

/// <summary>The migration version for which initialization last completed every step; null when it never did.</summary>
public sealed class GetInitializedVersionQuery
{
    public static Task<long?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            SqlResource.For<GetInitializedVersionQuery>(),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
    }
}
