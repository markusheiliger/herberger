using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Stores a job's new state after one of its attempts ended. Returns false when the job changed in between.</summary>
public sealed record SaveJobStateCommand(Guid Id, string State, int AttemptCount, string? FailureReason, int ExpectedVersion)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<SaveJobStateCommand>(),
            new { Id, State, AttemptCount, FailureReason, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
