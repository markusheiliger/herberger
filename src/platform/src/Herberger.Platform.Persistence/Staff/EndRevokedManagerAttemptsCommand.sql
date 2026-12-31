WITH pending AS (
    SELECT a.id
    FROM app.job_attempt a
    JOIN app.staff_manager m ON m.id = a.manager_id
    WHERE m.id = @Id AND m.status = 'revoked' AND a.ended_at IS NULL
    ORDER BY a.id
    LIMIT 100 FOR UPDATE OF a
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = 'failed', failure_reason = @Reason
FROM pending
WHERE a.id = pending.id
RETURNING a.id AS attempt_id, a.job_id;
