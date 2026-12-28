using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Exchanges a refresh token once for a new one. Presenting an already-rotated token revokes every refresh token of that member.</summary>
public sealed record RotateRefreshTokenCommand(byte[] TokenHash, Guid NewId, byte[] NewTokenHash, DateTimeOffset NewExpiresAt, DateTimeOffset Now)
{
    public async Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Take the member lock in a separate statement so the rotation sees tokens issued by the previous transaction.
        if (await new LockRefreshTokenMemberQuery(TokenHash).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        return await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<RotateRefreshTokenCommand>(),
            new { TokenHash, NewId, NewTokenHash, NewExpiresAt, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
