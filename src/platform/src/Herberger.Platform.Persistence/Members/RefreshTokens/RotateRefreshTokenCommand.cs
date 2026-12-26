using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Exchanges a refresh token once for a new one. Presenting an already-rotated token revokes every refresh token of its member (data-model.md Member Refresh Token rules).</summary>
public sealed record RotateRefreshTokenCommand(byte[] TokenHash, Guid NewId, byte[] NewTokenHash, DateTimeOffset NewExpiresAt, DateTimeOffset Now)
{
    public async Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var results = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<RotateRefreshTokenCommand>(),
            new { TokenHash, NewId, NewTokenHash, NewExpiresAt, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        await results.ReadSingleOrDefaultAsync<Guid?>().ConfigureAwait(false);
        return await results.ReadSingleOrDefaultAsync<Guid?>().ConfigureAwait(false);
    }
}
