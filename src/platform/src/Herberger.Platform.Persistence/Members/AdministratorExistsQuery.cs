using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Checks whether the stamp already has a non-revoked administrator, including pending invitations.</summary>
public static class AdministratorExistsQuery
{
    public static Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(AdministratorExistsQuery)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
    }
}
