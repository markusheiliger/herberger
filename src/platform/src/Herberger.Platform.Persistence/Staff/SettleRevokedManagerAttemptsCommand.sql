WITH page AS (
    SELECT id FROM app.job_attempt
    WHERE manager_id = @ManagerId AND ended_at IS NULL
    ORDER BY job_id, id
    LIMIT 100
    FOR UPDATE
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = 'failed', failure_reason = @Reason
FROM page
WHERE a.id = page.id
RETURNING a.id AS attempt_id, a.job_id;
