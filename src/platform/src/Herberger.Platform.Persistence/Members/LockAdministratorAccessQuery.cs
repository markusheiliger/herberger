using Dapper;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Revalidates administrator access and holds the member row until the write transaction ends.</summary>
public sealed record LockAdministratorAccessQuery(Guid Id, string SecurityStamp)
{
    public async Task<DenialReason?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Transaction is null)
        {
            throw new InvalidOperationException("Administrator write access requires a transaction.");
        }

        var administrator = await session.Connection.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
            SqlResource.For<LockAdministratorAccessQuery>(), new { Id, SecurityStamp }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return administrator switch
        {
            true => null,
            false => DenialReason.Forbidden,
            null => DenialReason.Revoked,
        };
    }
}
