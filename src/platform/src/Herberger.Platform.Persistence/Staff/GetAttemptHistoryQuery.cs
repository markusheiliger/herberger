using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

public sealed record AttemptProgressRow(string TraceId, int Count, DateTimeOffset? FirstAt, DateTimeOffset? LastAt, short? LastPercent);

public sealed record AttemptEventRow(long Id, string Kind, DateTimeOffset OccurredAt, string? Detail);

public sealed record AttemptRejectionRow(string ErrorType, int Count, DateTimeOffset FirstAt, DateTimeOffset LastAt);

public sealed record AttemptHistoryRow(AttemptProgressRow Progress, IReadOnlyList<AttemptEventRow> Events, IReadOnlyList<AttemptRejectionRow> Rejections);

/// <summary>Reads one keyset page of events and the grouped progress and rejections for an attempt.</summary>
public sealed record GetAttemptHistoryQuery(Guid AttemptId, long AfterId, int Limit)
{
    public async Task<AttemptHistoryRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Limit, 100);
        await using var rows = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<GetAttemptHistoryQuery>(), this, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var progress = await rows.ReadSingleOrDefaultAsync<AttemptProgressRow?>().ConfigureAwait(false);
        var events = (await rows.ReadAsync<AttemptEventRow>().ConfigureAwait(false)).AsList();
        var rejections = (await rows.ReadAsync<AttemptRejectionRow>().ConfigureAwait(false)).AsList();
        return progress is null ? null : new AttemptHistoryRow(progress, events, rejections);
    }
}
