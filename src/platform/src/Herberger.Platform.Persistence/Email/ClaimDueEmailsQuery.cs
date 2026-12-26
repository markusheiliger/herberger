using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// Claims one due email. Its new next-attempt timestamp serves as the lease deadline and fences updates.
/// </summary>
public sealed record ClaimDueEmailsQuery(DateTimeOffset Now, TimeSpan Lease)
{
    public Task<EmailDeliveryRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<ClaimDueEmailsQuery>(),
            new { Now, LeaseUntil = Now + Lease },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
