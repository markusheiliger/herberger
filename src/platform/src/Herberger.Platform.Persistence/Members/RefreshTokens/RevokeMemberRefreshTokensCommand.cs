using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.RefreshTokens;

/// <summary>Revokes every refresh token of a member, for example after a password reset.</summary>
public sealed record RevokeMemberRefreshTokensCommand(Guid MemberId, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RevokeMemberRefreshTokensCommand>(),
            new { MemberId, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
