using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members.Tokens;

/// <summary>Stores a single-use invitation or recovery token as its SHA-256 hash (data-model.md Member Token).</summary>
public sealed record InsertMemberTokenCommand(Guid Id, Guid MemberId, MemberTokenPurpose Purpose, byte[] TokenHash, DateTimeOffset ExpiresAt)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<InsertMemberTokenCommand>(),
            new { Id, MemberId, Purpose = EnumText.ToText(Purpose), TokenHash, ExpiresAt },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
