UPDATE app.media_deletion
SET status = 'retrying', next_attempt_at = @NextAttemptAt
WHERE id = @Id AND completed_at IS NULL;
