using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Loads a job without locking it.</summary>
public sealed record GetJobQuery(Guid Id)
{
    public Task<JobRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<JobRow?>(new CommandDefinition(
            SqlResource.For<GetJobQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
