WITH revoked AS (
    UPDATE app.staff_manager
    SET status = 'revoked', revoked_by = @RevokedBy, revoked_at = @Now
    WHERE id = @Id AND status = 'active'
    RETURNING id
), ended AS (
    UPDATE app.job_attempt a
    SET ended_at = @Now, result = 'failed', failure_reason = @Reason
    FROM revoked r
    WHERE a.manager_id = r.id AND a.ended_at IS NULL
    RETURNING a.id AS attempt_id, a.job_id
)
SELECT r.id AS manager_id, e.attempt_id, e.job_id
FROM revoked r LEFT JOIN ended e ON true;
