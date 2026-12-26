WITH targets AS (
    UPDATE app.analysis an
    SET stage = 'withdrawn', stage_changed_at = @Now, failure_reason = NULL
    FROM app.video v
    JOIN app.match m ON m.id = v.match_id
    WHERE an.video_id = v.id
      AND an.stage NOT IN ('completed', 'failed', 'withdrawn')
      AND (@AnalysisId::uuid IS NULL OR an.id = @AnalysisId)
      AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
      AND (@MatchId::uuid IS NULL OR m.id = @MatchId)
      AND (@TeamId::uuid IS NULL OR m.team_id = @TeamId)
    RETURNING an.id
), jobs AS (
    UPDATE app.job j
    SET state = 'withdrawn', version = j.version + 1
    FROM targets t
    WHERE j.analysis_id = t.id AND j.state IN ('available', 'claimed')
    RETURNING j.id
), attempts AS (
    UPDATE app.job_attempt a
    SET ended_at = @Now, result = 'withdrawn', failure_reason = 'the analysis was withdrawn'
    FROM jobs
    WHERE a.job_id = jobs.id AND a.ended_at IS NULL
    RETURNING a.id
)
INSERT INTO app.withdrawal_wakeup (job_id, not_before)
SELECT id, @Now FROM jobs
ON CONFLICT (job_id) DO NOTHING;
