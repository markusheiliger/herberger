using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Withdraws unfinished analyses, invalidates their open claims, and queues workflow wakeups in the same transaction.</summary>
public sealed record WithdrawAnalysisCommand(Guid? AnalysisId, Guid? VideoId, Guid? MatchId, Guid? TeamId, DateTimeOffset Now)
{
    public static WithdrawAnalysisCommand ForAnalysis(Guid id, DateTimeOffset now) => new(id, null, null, null, now);

    public static WithdrawAnalysisCommand ForVideo(Guid id, DateTimeOffset now) => new(null, id, null, null, now);

    public static WithdrawAnalysisCommand ForMatch(Guid id, DateTimeOffset now) => new(null, null, id, null, now);

    public static WithdrawAnalysisCommand ForTeam(Guid id, DateTimeOffset now) => new(null, null, null, id, now);

    public async Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (new[] { AnalysisId, VideoId, MatchId, TeamId }.Count(id => id is not null) != 1)
        {
            throw new InvalidOperationException("Withdraw exactly one analysis, video, match or team.");
        }

        var parameters = new { AnalysisId, VideoId, MatchId, TeamId, Now };
        var targetCount = await session.Connection.QuerySingleAsync<long>(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>("LockTargets"),
            parameters,
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (targetCount == 0)
        {
            return;
        }

        // The archive/delete locks prevent new analyses in scope. Use a fresh snapshot to see
        // attempts committed while waiting for the analysis locks.
        await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>(),
            parameters,
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
