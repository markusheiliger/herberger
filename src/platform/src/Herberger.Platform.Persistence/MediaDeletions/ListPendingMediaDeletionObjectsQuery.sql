SELECT object_key FROM app.media_deletion_object
WHERE media_deletion_id = @Id AND removed_at IS NULL
ORDER BY object_key
LIMIT @Limit;
