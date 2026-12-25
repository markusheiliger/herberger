using Dapper;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Records progress on an open attempt, which renews its claim (FR-030). Returns false when the attempt already ended.</summary>
public sealed record RecordProgressCommand(Guid AttemptId, short? Percent, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<RecordProgressCommand>(),
            new { AttemptId, Percent, Now, NotExpiredAfter = Now - JobAttempt.ClaimLifetime },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
