using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Ends a bounded batch of stale claims, or open claims owned by revoked Managers.</summary>
public sealed record ExpireStaleClaimsCommand(DateTimeOffset Cutoff, string Reason, DateTimeOffset Now, bool Revoked)
{
    public const int BatchSize = 100;

    public async Task<IReadOnlyList<SweptAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<SweptAttempt>(new CommandDefinition(
            SqlResource.For<ExpireStaleClaimsCommand>(),
            new { Cutoff, Reason, Now, Revoked, BatchSize },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
