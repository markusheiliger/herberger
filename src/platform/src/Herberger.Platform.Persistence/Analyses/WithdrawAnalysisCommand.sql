WITH targets AS (
    UPDATE app.analysis an
    SET stage = 'withdrawn', stage_changed_at = @Now, failure_reason = NULL
    WHERE an.id = ANY(@AnalysisIds)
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
