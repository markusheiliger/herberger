WITH stale AS (
    SELECT a.id FROM app.job_attempt a
    JOIN app.staff_manager m ON m.id = a.manager_id
    WHERE a.ended_at IS NULL AND COALESCE(a.last_progress_at, a.claimed_at) <= @Cutoff AND m.status = 'active'
    ORDER BY COALESCE(a.last_progress_at, a.claimed_at), a.id
    LIMIT 100 FOR UPDATE OF a SKIP LOCKED
), ended AS (
    UPDATE app.job_attempt a
    SET ended_at = @Now, result = 'expired', failure_reason = @Reason
    FROM stale WHERE a.id = stale.id
    RETURNING a.id AS attempt_id, a.job_id
), recorded AS (
    INSERT INTO app.job_attempt_event (attempt_id, kind, occurred_at, detail)
    SELECT attempt_id, 'expired', @Now, jsonb_build_object('failureReason', @Reason::text) FROM ended
)
SELECT attempt_id, job_id FROM ended;
