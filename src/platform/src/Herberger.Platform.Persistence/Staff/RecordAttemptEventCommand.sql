INSERT INTO app.job_attempt_event (attempt_id, kind, occurred_at, detail)
VALUES (@AttemptId, @Kind, @Now, jsonb_build_object('kind', @UploadKind::text, 'sizeBytes', @SizeBytes::bigint));
