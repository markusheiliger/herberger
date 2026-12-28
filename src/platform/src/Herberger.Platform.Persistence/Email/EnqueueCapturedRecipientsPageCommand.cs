using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

public sealed record EnqueueCapturedRecipientsPageCommand(int Limit, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<CapturedJobFailureRecipient>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.Connection.QueryAsync<CapturedJobFailureRecipient>(new CommandDefinition(
            SqlResource.For<EnqueueCapturedRecipientsPageCommand>(), new { Limit, Now }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
    }
}

public sealed record CapturedJobFailureRecipient(Guid JobId, Guid AnalysisId, string JobKind, int AttemptCount, string FailureReason, string Email);
