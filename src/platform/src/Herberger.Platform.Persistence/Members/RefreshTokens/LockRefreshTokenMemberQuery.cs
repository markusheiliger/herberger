using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

internal sealed record LockRefreshTokenMemberQuery(byte[] TokenHash)
{
    public Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken) =>
        session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<LockRefreshTokenMemberQuery>(), new { TokenHash }, session.Transaction, cancellationToken: cancellationToken));
}
