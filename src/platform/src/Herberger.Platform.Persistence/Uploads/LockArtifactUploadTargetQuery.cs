using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Locks the video and analysis, in deletion order, before an artifact upload can finalize.</summary>
public sealed record LockArtifactUploadTargetQuery(Guid AttemptId)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var analysisId = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT an.id
            FROM app.video v
            JOIN app.analysis an ON an.video_id = v.id
            JOIN app.job j ON j.analysis_id = an.id
            JOIN app.job_attempt a ON a.job_id = j.id
            WHERE a.id = @AttemptId AND v.deleted_at IS NULL
            FOR SHARE OF v
            """, new { AttemptId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return analysisId is not null && await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            """
            SELECT id FROM app.analysis
            WHERE id = @analysisId AND stage NOT IN ('withdrawn', 'completed', 'failed')
            FOR SHARE
            """, new { analysisId }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false) is not null;
    }
}
