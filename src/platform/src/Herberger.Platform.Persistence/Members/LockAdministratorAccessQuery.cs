using Dapper;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Revalidates administrator access and holds the member row until the write transaction ends.
/// Member changes may update the caller, so they acquire the stronger lock up front.
/// </summary>
public sealed record LockAdministratorAccessQuery(Guid Id, string SecurityStamp, bool ForUpdate)
{
    public async Task<DenialReason?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Transaction is null)
        {
            throw new InvalidOperationException("Administrator write access requires a transaction.");
        }

        var sql = SqlResource.For<LockAdministratorAccessQuery>() + (ForUpdate ? "\nFOR NO KEY UPDATE;" : "\nFOR SHARE;");
        var administrator = await session.Connection.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
            sql, new { Id, SecurityStamp }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return administrator switch
        {
            true => null,
            false => DenialReason.Forbidden,
            null => DenialReason.Revoked,
        };
    }
}
