using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Writes the fields Identity changes: password, security stamp, lockout and email.</summary>
public sealed record SaveMemberAuthCommand(Member Member, int? ExpectedVersion = null)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var affected = await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<SaveMemberAuthCommand>(),
            new
            {
                Member.Id,
                Member.Email,
                Member.PasswordHash,
                Member.SecurityStamp,
                Member.AccessFailedCount,
                Member.LockoutEnd,
                Status = EnumText.ToText(Member.Status),
                Member.ActivatedAt,
                ExpectedVersion,
            },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return affected == 1;
    }
}
