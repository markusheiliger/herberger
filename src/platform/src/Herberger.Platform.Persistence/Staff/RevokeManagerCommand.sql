WITH revoked AS (
    UPDATE app.staff_manager
    SET status = 'revoked', revoked_by = @RevokedBy, revoked_at = @Now
    WHERE id = @Id AND status = 'active'
    RETURNING id
)
UPDATE app.job_attempt a
SET ended_at = @Now, result = 'failed', failure_reason = @Reason, revocation_pending = true
FROM revoked r
WHERE a.manager_id = r.id AND a.ended_at IS NULL;
