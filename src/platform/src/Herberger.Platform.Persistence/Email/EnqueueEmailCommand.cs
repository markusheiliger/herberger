using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Queues an email in the caller's transaction, so a rolled-back change sends nothing (research R11).</summary>
public sealed record EnqueueEmailCommand(Guid Id, string Template, string Recipient, string ModelJson, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<EnqueueEmailCommand>(),
            new { Id, Template, Recipient, ModelJson, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
