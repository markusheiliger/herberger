using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

public sealed record LockUploadSessionQuery(Guid Id)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int>(new CommandDefinition(
            "SELECT 1 FROM app.upload_session WHERE id = @Id FOR UPDATE",
            new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
