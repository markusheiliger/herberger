using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Loads one job attempt with its job's kind and analysis.</summary>
public sealed record GetJobAttemptQuery(Guid Id)
{
    public Task<JobAttemptRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<JobAttemptRow?>(new CommandDefinition(
            SqlResource.For<GetJobAttemptQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
