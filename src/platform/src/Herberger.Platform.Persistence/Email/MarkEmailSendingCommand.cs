using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Persists the attempt before the relay is contacted.</summary>
public sealed record MarkEmailSendingCommand(Guid Id, DateTimeOffset SendingUntil)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<MarkEmailSendingCommand>(), new { Id, SendingUntil }, session.Transaction,
            cancellationToken: cancellationToken));
    }
}
