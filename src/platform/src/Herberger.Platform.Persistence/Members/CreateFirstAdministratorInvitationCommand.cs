using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Creates the invited first administrator and their invitation token, unless an administrator who isn't
/// revoked already exists. Runs inside the initialization transaction, which also queues the invitation email.
/// Returns whether a member was created.
/// </summary>
public sealed record CreateFirstAdministratorInvitationCommand(
    Member Member, Guid TokenId, byte[] TokenHash, DateTimeOffset TokenExpiresAt)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        // The first result is the advisory lock; the second says whether a member was created.
        using var results = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<CreateFirstAdministratorInvitationCommand>(),
            new
            {
                Member.Id,
                Member.Email,
                Member.DisplayName,
                Status = EnumText.ToText(Member.Status),
                Member.SecurityStamp,
                Member.InvitedAt,
                TokenId,
                TokenHash,
                TokenExpiresAt,
                Purpose = EnumText.ToText(MemberTokenPurpose.Invitation),
            },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        await results.ReadAsync().ConfigureAwait(false);
        return await results.ReadSingleAsync<bool>().ConfigureAwait(false);
    }
}
