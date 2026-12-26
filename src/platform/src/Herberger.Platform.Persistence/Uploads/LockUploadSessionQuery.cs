using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

public sealed record LockUploadSessionQuery(Guid Id)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For<LockUploadSessionQuery>(),
            new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
