using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Serializes changes that can remove an active administrator, so concurrent demotions or revocations cannot
/// leave the club without one (FR-012). Held until the transaction ends.
/// </summary>
public static class LockAdministratorsCommand
{
    public static Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(LockAdministratorsCommand)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
    }
}
