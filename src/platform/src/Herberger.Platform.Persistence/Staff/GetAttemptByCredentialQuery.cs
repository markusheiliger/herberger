using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Finds the attempt a job credential belongs to, by the credential's hash (research R3).</summary>
public sealed record GetAttemptByCredentialQuery(byte[] CredentialHash)
{
    public Task<JobAttemptRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<JobAttemptRow?>(new CommandDefinition(
            SqlResource.For<GetAttemptByCredentialQuery>(),
            new { CredentialHash },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
