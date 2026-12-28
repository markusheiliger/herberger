using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Stores a newly invited member (data-model.md Member.email, Member.display_name, Member.is_administrator).
/// Returns false when the ID or email address already belongs to a member.
/// </summary>
public sealed record InviteMemberCommand(Member Member)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var id = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<InviteMemberCommand>(),
            new
            {
                Member.Id,
                Member.Email,
                Member.DisplayName,
                Member.IsAdministrator,
                Status = EnumText.ToText(Member.Status),
                Member.SecurityStamp,
                Member.InvitedBy,
                Member.InvitedAt,
            },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return id is not null;
    }
}
