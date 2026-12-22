using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Revokes one refresh token on sign-out; revoking an unknown or already revoked token does nothing.</summary>
public sealed record RevokeRefreshTokenCommand(byte[] TokenHash, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RevokeRefreshTokenCommand>(),
            new { TokenHash, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
