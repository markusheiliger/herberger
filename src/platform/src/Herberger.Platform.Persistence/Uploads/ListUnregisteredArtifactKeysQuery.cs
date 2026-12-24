using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Finds completed Staff uploads whose objects are not tracked by an artifact record.</summary>
public sealed record ListUnregisteredArtifactKeysQuery(Guid? VideoId, Guid[]? AnalysisIds)
{
    public async Task<IReadOnlyList<string>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var keys = await session.Connection.QueryAsync<string>(new CommandDefinition(
            """
            SELECT u.target_key
            FROM app.analysis an
            JOIN app.job j ON j.analysis_id = an.id
            JOIN app.job_attempt a ON a.job_id = j.id
            JOIN app.upload_session u ON u.owner_job_attempt_id = a.id
            WHERE (@VideoId::uuid IS NULL OR an.video_id = @VideoId)
              AND (@AnalysisIds::uuid[] IS NULL OR an.id = ANY(@AnalysisIds))
              AND u.purpose = 'artifact' AND u.status = 'completed'
              AND NOT EXISTS (SELECT 1 FROM app.artifact ar WHERE ar.id = u.result_id)
            """, new { VideoId, AnalysisIds }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return keys.AsList();
    }
}
