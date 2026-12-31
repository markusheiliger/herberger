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
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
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
            cancellationToken: cancellationToken));
    }
}
