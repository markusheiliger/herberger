using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// <c>failed → queued</c>: an administrator retries a failed delivery, which gets a fresh set of automatic
/// attempts (data-model.md Email Delivery). Returns whether the delivery exists and whether the retry was accepted.
/// </summary>
public sealed record RetryEmailDeliveryCommand(Guid Id, DateTimeOffset Now, Guid? OperationId = null)
{
    public async Task<(bool Found, bool Retried)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var transaction = session.Transaction ?? throw new InvalidOperationException("Retrying an email requires a write transaction.");
        var found = await session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For<RetryEmailDeliveryCommand>("LockDelivery"),
            new { Id }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (!found)
        {
            return (false, false);
        }

        // A separate statement sees the receipt and delivery state committed by the previous lock holder.
        var retried = await session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<RetryEmailDeliveryCommand>(),
            new { Id, Now, OperationId },
            transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return (true, retried);
    }
}
