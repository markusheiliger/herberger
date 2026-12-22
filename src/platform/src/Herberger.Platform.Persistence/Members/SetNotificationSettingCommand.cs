using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Turns a member's notification emails on or off (data-model.md Member.notification_emails_enabled, FR-038b).</summary>
public sealed record SetNotificationSettingCommand(Guid Id, bool Enabled)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<SetNotificationSettingCommand>(),
            new { Id, Enabled },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
