using Dapper;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Updates notification emails only if the member and their credential still have access (FR-038b).</summary>
public sealed record SetNotificationSettingCommand(Guid Id, string SecurityStamp, bool RequireAdministrator, bool Enabled)
{
    public async Task<DenialReason?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var outcome = await session.Connection.QuerySingleAsync<string>(new CommandDefinition(
            SqlResource.For<SetNotificationSettingCommand>(),
            new { Id, SecurityStamp, RequireAdministrator, Enabled },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return outcome switch
        {
            "updated" => null,
            "forbidden" => DenialReason.Forbidden,
            "revoked" => DenialReason.Revoked,
            _ => throw new InvalidOperationException($"Unexpected notification setting outcome: {outcome}."),
        };
    }
}
