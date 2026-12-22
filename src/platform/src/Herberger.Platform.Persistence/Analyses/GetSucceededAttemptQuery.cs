using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>The attempt whose success ended a job, with its stored outcome.</summary>
public sealed record GetSucceededAttemptQuery(Guid JobId)
{
    public Task<Staff.JobAttemptRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<Staff.JobAttemptRow?>(new CommandDefinition(
            SqlResource.For<GetSucceededAttemptQuery>(),
            new { JobId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
