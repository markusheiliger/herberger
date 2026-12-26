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

        var targets = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>("LockTargets"),
            new { AnalysisId, VideoId, MatchId, TeamId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var analysisIds = targets.ToArray();
        if (analysisIds.Length == 0)
        {
            return;
        }

        // Take a fresh snapshot after waiting for any claims that were granted before withdrawal.
        await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>(),
            new { AnalysisIds = analysisIds, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
