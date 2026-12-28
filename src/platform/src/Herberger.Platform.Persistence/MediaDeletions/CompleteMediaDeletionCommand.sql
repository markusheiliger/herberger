UPDATE app.media_deletion
SET status = 'completed', completed_at = @Now, next_attempt_at = NULL
WHERE id = @Id AND completed_at IS NULL AND NOT discovering AND remaining_objects = 0;
