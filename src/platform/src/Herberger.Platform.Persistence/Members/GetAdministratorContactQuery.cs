using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>The display name of an active administrator, named when a member lacks administrator access.</summary>
public static class GetAdministratorContactQuery
{
    public static Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            SqlResource.For(typeof(GetAdministratorContactQuery)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
    }
}
