using Dapper;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.AccessDenials;

/// <summary>Writes one Access Denial audit entry (FR-005). <see cref="Operation"/> is a route template without values.</summary>
public sealed record RecordAccessDenialCommand(
    Guid Id, DateTimeOffset OccurredAt, CallerKind CallerKind, Guid? CallerId, string Operation, DenialReason Reason)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordAccessDenialCommand>(),
            new
            {
                Id,
                OccurredAt,
                CallerKind = EnumText.ToText(CallerKind),
                CallerId,
                Operation,
                Reason = EnumText.ToText(Reason),
            },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
