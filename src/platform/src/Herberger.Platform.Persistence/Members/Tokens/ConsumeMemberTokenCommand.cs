using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.Tokens;

/// <summary>
/// Marks a token used and returns its member, but only once and only before it expires (data-model.md
/// MemberToken.used_at, MemberToken.expires_at). Returns null for an unknown, used or expired token.
/// </summary>
public sealed record ConsumeMemberTokenCommand(byte[] TokenHash, MemberTokenPurpose Purpose, DateTimeOffset Now)
{
    public Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<ConsumeMemberTokenCommand>(),
            new { TokenHash, Purpose = EnumText.ToText(Purpose), Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
