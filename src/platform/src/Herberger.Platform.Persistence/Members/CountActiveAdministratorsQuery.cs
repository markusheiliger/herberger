using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Counts members with administrator access whose status is active (FR-012).</summary>
public static class CountActiveAdministratorsQuery
{
    public static Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<int>(new CommandDefinition(
            SqlResource.For(typeof(CountActiveAdministratorsQuery)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
    }
}
