UPDATE app.video
SET deleted_at = @Now, version = version + 1
WHERE id = @Id AND version = @ExpectedVersion AND deleted_at IS NULL
RETURNING source_key, playback_key;
