WITH removed AS (
    UPDATE app.media_deletion_object
    SET removed_at = @Now
    WHERE media_deletion_id = @Id AND object_key = @ObjectKey AND removed_at IS NULL AND @Confirmed
    RETURNING 1
)
UPDATE app.media_deletion
SET status = CASE WHEN @Confirmed THEN 'pending' ELSE 'retrying' END,
    remaining_objects = remaining_objects - (SELECT count(*)::integer FROM removed)
WHERE id = @Id AND completed_at IS NULL;
