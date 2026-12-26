using Dapper;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Stores the first reported outcome of an open attempt and ends it (FR-031). Returns null when the attempt had already ended; the caller then reads the stored outcome.</summary>
public sealed record RecordOutcomeCommand(Guid AttemptId, string Result, string? FailureReason, string PayloadJson, DateTimeOffset Now)
{
    public Task<EndedAttempt?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<EndedAttempt?>(new CommandDefinition(
            SqlResource.For<RecordOutcomeCommand>(),
            new { AttemptId, Result, FailureReason, PayloadJson, Now, NotExpiredAfter = Now - JobAttempt.ClaimLifetime },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
