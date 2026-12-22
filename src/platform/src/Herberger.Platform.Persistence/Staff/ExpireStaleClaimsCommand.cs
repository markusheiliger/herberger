using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Ends every open attempt without progress since the cutoff as expired (FR-030).</summary>
public sealed record ExpireStaleClaimsCommand(DateTimeOffset Cutoff, string Reason, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<EndedAttempt>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<EndedAttempt>(new CommandDefinition(
            SqlResource.For<ExpireStaleClaimsCommand>(),
            new { Cutoff, Reason, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
