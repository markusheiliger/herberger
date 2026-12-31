using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Claims a job with a guarded update and returns the new attempt's trace ID, or null if it couldn't be claimed (SC-010).</summary>
public sealed record ClaimJobCommand(Guid JobId, int ExpectedVersion, int AttemptNumber, Guid AttemptId, Guid ManagerId, byte[] CredentialHash, DateTimeOffset Now)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
            SqlResource.For<ClaimJobCommand>(),
            new { JobId, ExpectedVersion, AttemptNumber, AttemptId, ManagerId, CredentialHash, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
