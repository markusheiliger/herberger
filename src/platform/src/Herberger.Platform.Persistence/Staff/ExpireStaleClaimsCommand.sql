WITH stale AS (
    SELECT id
    FROM app.job_attempt
    WHERE ended_at IS NULL AND COALESCE(last_progress_at, claimed_at) <= @Cutoff
    ORDER BY COALESCE(last_progress_at, claimed_at), id
    LIMIT @Limit
    FOR UPDATE SKIP LOCKED
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = 'expired', failure_reason = @Reason
FROM stale
WHERE a.id = stale.id
RETURNING a.id AS attempt_id, a.job_id;
