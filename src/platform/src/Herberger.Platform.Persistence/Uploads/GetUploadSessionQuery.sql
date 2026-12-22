SELECT id, purpose, owner_member_id, owner_job_attempt_id, match_id, file_name, content_type, target_key, s3_upload_id,
       declared_size, part_size, part_count, status, result_id, created_at, last_activity_at
FROM app.upload_session
WHERE id = @Id;

SELECT part_number, etag, size_bytes
FROM app.upload_part
WHERE upload_session_id = @Id
ORDER BY part_number;
