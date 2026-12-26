using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Locks the parent analysis before any job or attempt locks are taken by a state transition.</summary>
public sealed record LockJobAnalysisQuery
{
    private LockJobAnalysisQuery(Guid? jobId, Guid? attemptId, Guid? managerId) =>
        (JobId, AttemptId, ManagerId) = (jobId, attemptId, managerId);

    private Guid? JobId { get; }

    private Guid? AttemptId { get; }

    private Guid? ManagerId { get; }

    public static LockJobAnalysisQuery ForJob(Guid jobId) => new(jobId, null, null);

    public static LockJobAnalysisQuery ForOwnedOpenAttempt(Guid attemptId, Guid managerId) => new(null, attemptId, managerId);

    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<LockJobAnalysisQuery>(),
            new { JobId, AttemptId, ManagerId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
