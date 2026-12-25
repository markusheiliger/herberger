WITH aborted AS (
    UPDATE app.upload_session
    SET status = 'aborted', last_activity_at = @Now, cleanup_due_at = @Now
    WHERE id = @Id AND status = 'open'
    RETURNING id
),
removed AS (
    DELETE FROM app.upload_part WHERE upload_session_id IN (SELECT id FROM aborted)
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM aborted);
