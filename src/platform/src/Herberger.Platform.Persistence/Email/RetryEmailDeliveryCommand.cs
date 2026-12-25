using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// <c>failed → queued</c>: an administrator retries a failed delivery, which gets a fresh set of automatic
/// attempts (data-model.md Email Delivery). Returns whether the delivery exists and whether it was queued.
/// </summary>
public sealed record RetryEmailDeliveryCommand(Guid Id, DateTimeOffset Now, Guid? OperationId = null)
{
    public async Task<(bool Found, bool Retried)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await session.Connection.ExecuteAsync(new CommandDefinition(
            "SELECT 1 FROM app.email_delivery WHERE id = @Id FOR UPDATE",
            new { Id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return await session.Connection.QuerySingleAsync<(bool Found, bool Retried)>(new CommandDefinition(
            SqlResource.For<RetryEmailDeliveryCommand>(),
            new { Id, Now, OperationId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
