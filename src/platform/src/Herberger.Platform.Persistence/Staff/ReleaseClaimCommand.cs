using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Ends a Manager's own open attempt as failed ("released by Manager"). Returns null when the attempt isn't the Manager's or already ended.</summary>
public sealed record ReleaseClaimCommand(Guid AttemptId, Guid ManagerId, string Reason, DateTimeOffset Now)
{
    public Task<EndedAttempt?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<EndedAttempt?>(new CommandDefinition(
            SqlResource.For<ReleaseClaimCommand>(),
            new { AttemptId, ManagerId, Reason, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
