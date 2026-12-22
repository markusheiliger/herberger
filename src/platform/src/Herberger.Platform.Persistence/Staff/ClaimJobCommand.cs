using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Claims a job with a guarded update on Job.state and Job.version, and creates the attempt, so that exactly one of any number of concurrent claimants wins (SC-010). Returns false for the others.</summary>
public sealed record ClaimJobCommand(Guid JobId, int ExpectedVersion, int AttemptNumber, Guid AttemptId, Guid ManagerId, byte[] CredentialHash, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<ClaimJobCommand>(),
            new { JobId, ExpectedVersion, AttemptNumber, AttemptId, ManagerId, CredentialHash, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
