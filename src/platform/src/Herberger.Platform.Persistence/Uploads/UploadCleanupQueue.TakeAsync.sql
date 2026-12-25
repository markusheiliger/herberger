SELECT id, target_key, s3_upload_id FROM app.upload_session
WHERE status = 'aborted' AND cleanup_due_at <= @now
ORDER BY cleanup_due_at, id LIMIT @BatchSize FOR UPDATE SKIP LOCKED
