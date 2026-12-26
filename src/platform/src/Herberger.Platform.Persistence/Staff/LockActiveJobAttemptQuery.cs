using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Serializes writes with manager revocation, attempt settlement and withdrawal.</summary>
public sealed record LockActiveJobAttemptQuery(Guid Id, bool LockAnalysis = false)
{
    public async Task<JobAttemptRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        var owner = await new GetJobAttemptQuery(Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (owner is null || await new GetActiveManagerForUpdateQuery(owner.ManagerId)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        if (LockAnalysis && !await LockJobAnalysisQuery.ForJob(owner.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        await new LockJobAttemptQuery(Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var current = await new GetJobAttemptQuery(Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return current is { AnalysisStage: not "withdrawn" } ? current : null;
    }
}
