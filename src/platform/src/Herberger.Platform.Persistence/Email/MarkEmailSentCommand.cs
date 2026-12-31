using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Marks an email sent and removes single-use secrets, such as tokens, from its stored model.</summary>
public sealed record MarkEmailSentCommand(Guid Id, DateTimeOffset? SendingUntil, DateTimeOffset Now, IReadOnlyCollection<string> SecretModelKeys)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<MarkEmailSentCommand>(),
            new { Id, SendingUntil, Now, SecretModelKeys = SecretModelKeys.ToArray() },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
