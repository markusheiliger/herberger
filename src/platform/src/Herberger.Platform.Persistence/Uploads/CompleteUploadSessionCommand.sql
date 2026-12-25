WITH completed AS (
    UPDATE app.upload_session
    SET status = 'completed', result_id = @ResultId, last_activity_at = @Now,
        cleanup_due_at = CASE WHEN owner_job_attempt_id IS NOT NULL THEN @Now END
    WHERE id = @Id AND status = 'open'
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM completed);
