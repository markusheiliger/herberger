using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record GetEmailDeliveryQuery(Guid Id)
{
    public Task<EmailDeliveryRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<EmailDeliveryRow>(new CommandDefinition(
            SqlResource.For<GetEmailDeliveryQuery>(), new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
