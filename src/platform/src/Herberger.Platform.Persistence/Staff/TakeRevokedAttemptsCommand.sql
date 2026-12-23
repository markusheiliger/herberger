WITH pending AS (
    SELECT id
    FROM app.job_attempt
    WHERE revocation_pending
    ORDER BY id
    LIMIT @Limit
    FOR UPDATE SKIP LOCKED
)
UPDATE app.job_attempt a
SET revocation_pending = false
FROM pending
WHERE a.id = pending.id
RETURNING a.id AS attempt_id, a.job_id;
