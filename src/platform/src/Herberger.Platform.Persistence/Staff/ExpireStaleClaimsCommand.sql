WITH due AS (
    SELECT a.id
    FROM app.job_attempt a
    JOIN app.staff_manager m ON m.id = a.manager_id
    WHERE a.ended_at IS NULL
      AND ((@Revoked AND m.status = 'revoked')
        OR (NOT @Revoked AND m.status = 'active' AND COALESCE(a.last_progress_at, a.claimed_at) <= @Cutoff))
    ORDER BY a.id
    LIMIT @BatchSize
    FOR UPDATE OF a SKIP LOCKED
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = CASE WHEN @Revoked THEN 'failed' ELSE 'expired' END, failure_reason = @Reason
FROM due
WHERE a.id = due.id
RETURNING a.id AS attempt_id, a.job_id, a.manager_id;
