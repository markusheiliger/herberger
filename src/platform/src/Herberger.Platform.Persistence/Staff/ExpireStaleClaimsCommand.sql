WITH candidates AS NOT MATERIALIZED (
    SELECT a.id, j.analysis_id
    FROM app.job_attempt a
    JOIN app.job j ON j.id = a.job_id
    JOIN app.staff_manager m ON m.id = a.manager_id
    WHERE a.ended_at IS NULL
      AND ((@Revoked AND m.status = 'revoked')
        OR (NOT @Revoked AND m.status = 'active' AND COALESCE(a.last_progress_at, a.claimed_at) <= @Cutoff))
), locked_analyses AS MATERIALIZED (
    SELECT n.id
    FROM app.analysis n
    WHERE EXISTS (SELECT 1 FROM candidates c WHERE c.analysis_id = n.id)
    ORDER BY n.id
    LIMIT @BatchSize
    FOR NO KEY UPDATE OF n SKIP LOCKED
), due AS (
    SELECT a.id
    FROM locked_analyses n
    JOIN candidates c ON c.analysis_id = n.id
    JOIN app.job_attempt a ON a.id = c.id
    WHERE a.ended_at IS NULL AND (@Revoked OR COALESCE(a.last_progress_at, a.claimed_at) <= @Cutoff)
    ORDER BY a.id
    LIMIT @BatchSize
    FOR UPDATE OF a SKIP LOCKED
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = CASE WHEN @Revoked THEN 'failed' ELSE 'expired' END, failure_reason = @Reason
FROM due
WHERE a.id = due.id
RETURNING a.id AS attempt_id, a.job_id, a.manager_id;
