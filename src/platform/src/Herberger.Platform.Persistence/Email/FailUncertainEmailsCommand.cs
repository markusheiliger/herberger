using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record FailUncertainEmailsCommand(DateTimeOffset Now)
{
    public const string Error = "Delivery uncertain";

    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<FailUncertainEmailsCommand>(), new { Now, Error }, session.Transaction,
            cancellationToken: cancellationToken));
    }
}
