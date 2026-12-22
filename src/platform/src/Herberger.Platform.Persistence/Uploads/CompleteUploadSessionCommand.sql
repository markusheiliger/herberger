WITH completed AS (
    UPDATE app.upload_session
    SET status = 'completed', result_id = @ResultId, last_activity_at = @Now
    WHERE id = @Id AND status = 'open'
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM completed);
