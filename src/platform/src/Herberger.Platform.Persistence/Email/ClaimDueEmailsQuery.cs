using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// Takes queued emails that are due and pushes their next attempt back by <see cref="Lease"/>, so a crash
/// mid-send retries them later instead of losing them.
/// </summary>
public sealed record ClaimDueEmailsQuery(DateTimeOffset Now, int BatchSize, TimeSpan Lease)
{
    public async Task<IReadOnlyList<EmailDeliveryRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<ClaimDueEmailsQuery>(),
            new { Now, BatchSize, LeaseUntil = Now + Lease },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
