using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Withdraws every unfinished analysis of one analysis, video, match or team: their open jobs are withdrawn and open attempts end, which invalidates their job credentials. Returns the withdrawn jobs, whose workflows must be woken.</summary>
public sealed record WithdrawAnalysisCommand(Guid? AnalysisId, Guid? VideoId, Guid? MatchId, Guid? TeamId, DateTimeOffset Now)
{
    public static WithdrawAnalysisCommand ForAnalysis(Guid id, DateTimeOffset now) => new(id, null, null, null, now);

    public static WithdrawAnalysisCommand ForVideo(Guid id, DateTimeOffset now) => new(null, id, null, null, now);

    public static WithdrawAnalysisCommand ForMatch(Guid id, DateTimeOffset now) => new(null, null, id, null, now);

    public static WithdrawAnalysisCommand ForTeam(Guid id, DateTimeOffset now) => new(null, null, null, id, now);

    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (new[] { AnalysisId, VideoId, MatchId, TeamId }.Count(id => id is not null) != 1)
        {
            throw new InvalidOperationException("Withdraw exactly one analysis, video, match or team.");
        }

        var jobs = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>(),
            new { AnalysisId, VideoId, MatchId, TeamId, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return jobs.AsList();
    }
}
