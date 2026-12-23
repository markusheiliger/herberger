using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Queues a notification for each active administrator with notifications enabled (FR-038a, FR-038b).</summary>
public sealed record EnqueueAdministratorEmailsCommand(string Template, string ModelJson, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<EnqueueAdministratorEmailsCommand>(), new { Template, ModelJson, Now },
            session.Transaction, cancellationToken: cancellationToken));
    }
}
