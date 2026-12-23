using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Ends a bounded batch of open attempts without progress since the cutoff (FR-030).</summary>
public sealed record ExpireStaleClaimsCommand(DateTimeOffset Cutoff, string Reason, DateTimeOffset Now, int Limit)
{
    public async Task<IReadOnlyList<EndedAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<EndedAttempt>(new CommandDefinition(
            SqlResource.For<ExpireStaleClaimsCommand>(),
            new { Cutoff, Reason, Now, Limit },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
