using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record MarkEmailSendingCommand(Guid Id, DateTimeOffset SendingUntil)
{
    public Task<EmailDeliveryRow> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<MarkEmailSendingCommand>(), new { Id, SendingUntil }, session.Transaction,
            cancellationToken: cancellationToken));
    }
}
