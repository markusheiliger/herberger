UPDATE app.job_attempt
SET log_object_key = @ObjectKey, log_size_bytes = @SizeBytes
WHERE id = @AttemptId AND ended_at IS NULL AND log_object_key IS NULL;
