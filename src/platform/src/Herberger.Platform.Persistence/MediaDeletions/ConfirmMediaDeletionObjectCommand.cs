using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record ConfirmMediaDeletionObjectCommand(Guid Id, string Key, DateTimeOffset Now)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<ConfirmMediaDeletionObjectCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
