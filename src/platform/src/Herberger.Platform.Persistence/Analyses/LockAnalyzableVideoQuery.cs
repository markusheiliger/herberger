using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>
/// Checks that a video is accepted and visible, locking it and its match and team until the current transaction
/// commits. Withdrawal updates one of those rows before looking up analyses and jobs, so it either wins first
/// and makes this check fail, or waits and sees the newly created work.
/// </summary>
public sealed record LockAnalyzableVideoQuery(Guid VideoId)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var transaction = session.Transaction ?? throw new InvalidOperationException("Locking an analysis source requires a transaction.");
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<LockAnalyzableVideoQuery>(),
            new { VideoId },
            transaction,
            cancellationToken: cancellationToken));
    }
}
