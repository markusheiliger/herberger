WITH jobs AS (
    UPDATE app.job j
    SET state = 'withdrawn', version = j.version + 1
    WHERE j.analysis_id = ANY(@AnalysisIds) AND j.state IN ('available', 'claimed')
    RETURNING j.id
), attempts AS (
    UPDATE app.job_attempt a
    SET ended_at = @Now, result = 'withdrawn', failure_reason = 'the analysis was withdrawn'
    FROM jobs
    WHERE a.job_id = jobs.id AND a.ended_at IS NULL
    RETURNING a.id
)
SELECT id FROM app.job WHERE analysis_id = ANY(@AnalysisIds);
