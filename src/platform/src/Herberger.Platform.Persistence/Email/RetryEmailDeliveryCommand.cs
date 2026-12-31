using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>
/// <c>failed → queued</c>: an administrator retries a failed delivery, which gets a fresh set of automatic
/// attempts (data-model.md Email Delivery). A repeated operation ID returns its receipt without queuing again.
/// </summary>
public sealed record RetryEmailDeliveryCommand(Guid Id, DateTimeOffset Now, Guid? OperationId = null)
{
    public async Task<(bool Found, bool Accepted)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var results = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<RetryEmailDeliveryCommand>(),
            new { Id, Now, OperationId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var found = await results.ReadSingleOrDefaultAsync<bool>().ConfigureAwait(false);
        var accepted = await results.ReadSingleAsync<bool>().ConfigureAwait(false);
        return (found, accepted);
    }
}
