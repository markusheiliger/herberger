using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>Checks whether the first administrator has already been invited or activated.</summary>
public sealed class AdministratorExistsQuery
{
    public static Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For<AdministratorExistsQuery>(), transaction: session.Transaction, cancellationToken: cancellationToken));
    }
}
