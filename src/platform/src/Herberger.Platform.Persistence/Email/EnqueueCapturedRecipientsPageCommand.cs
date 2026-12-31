using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Enqueues one bounded page of captured job-failure recipients and checkpoints it atomically.</summary>
public sealed record EnqueueCapturedRecipientsPageCommand(int Limit, DateTimeOffset Now)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Limit, 100);
        return session.Connection.QuerySingleAsync<int>(new CommandDefinition(
            SqlResource.For<EnqueueCapturedRecipientsPageCommand>(), this, session.Transaction, cancellationToken: cancellationToken));
    }
}
