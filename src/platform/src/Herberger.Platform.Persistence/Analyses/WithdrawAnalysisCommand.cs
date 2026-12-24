using Dapper;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Persistence.Videos;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Withdraws unfinished analyses and ends open attempts. Returns their jobs, including terminal jobs whose outcomes the workflow may not have consumed.</summary>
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

        var analyses = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisCommand>(),
            new { AnalysisId, VideoId, MatchId, TeamId, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var ids = analyses.AsList();
        // Use a fresh statement snapshot to include jobs committed while the analysis update waited for its lock.
        if (ids.Count == 0)
        {
            return [];
        }

        var analysisIds = ids.ToArray();
        var jobs = await new WithdrawAnalysisJobsCommand(analysisIds, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (VideoId is null)
        {
            var keys = await new ListUnregisteredArtifactKeysQuery(null, analysisIds).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            await PendingMediaCleanup.EnqueueAsync(session, [.. keys], cancellationToken).ConfigureAwait(false);
        }

        return jobs;
    }
}
