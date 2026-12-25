using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Writes the fields Identity changes: password, security stamp, lockout and email.</summary>
public sealed record SaveMemberAuthCommand(Member Member)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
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
                Member.Version,
            },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (version is null)
        {
            return false;
        }

        Member.Version = version.Value;
        return true;
    }
}
