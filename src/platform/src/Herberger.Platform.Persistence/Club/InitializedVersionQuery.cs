using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>Reads the schema version for which one-shot startup completed.</summary>
public sealed class InitializedVersionQuery
{
    public static Task<long?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            SqlResource.For<InitializedVersionQuery>(), transaction: session.Transaction, cancellationToken: cancellationToken));
    }
}
