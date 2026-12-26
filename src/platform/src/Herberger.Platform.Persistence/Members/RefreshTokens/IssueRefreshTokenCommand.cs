using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Stores a new refresh token's hash; the token itself is only returned to the Client (data-model.md Member Refresh Token).</summary>
public sealed record IssueRefreshTokenCommand(Guid Id, Guid MemberId, string SecurityStamp, byte[] TokenHash, DateTimeOffset ExpiresAt, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<IssueRefreshTokenCommand>(),
            new { Id, MemberId, SecurityStamp, TokenHash, ExpiresAt, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
