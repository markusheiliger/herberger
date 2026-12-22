using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Exchanges a refresh token once for a new one and returns its member, or null when the token is unknown, expired or revoked. Presenting an already-rotated or revoked token revokes every refresh token of that member (data-model.md Member Refresh Token rules).</summary>
public sealed record RotateRefreshTokenCommand(byte[] TokenHash, Guid NewId, byte[] NewTokenHash, DateTimeOffset NewExpiresAt, DateTimeOffset Now)
{
    public Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<RotateRefreshTokenCommand>(),
            new { TokenHash, NewId, NewTokenHash, NewExpiresAt, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
