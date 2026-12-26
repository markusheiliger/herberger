SELECT target_key FROM app.upload_creation
WHERE cleanup_due_at <= @now
ORDER BY cleanup_due_at, target_key
LIMIT @BatchSize FOR UPDATE SKIP LOCKED
