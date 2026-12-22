using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Loads a job and locks it until the transaction ends.</summary>
public sealed record GetJobForUpdateQuery(Guid Id)
{
    public Task<JobRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<JobRow?>(new CommandDefinition(
            SqlResource.For<GetJobForUpdateQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
