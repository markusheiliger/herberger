using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Locks one upload session until the transaction ends and returns its current status.</summary>
public sealed record LockUploadSessionQuery(Guid Id)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For<LockUploadSessionQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
