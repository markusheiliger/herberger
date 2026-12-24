WITH aborted AS (
    UPDATE app.upload_session
    SET status = 'aborted', last_activity_at = @Now, multipart_cleanup_pending = true
    WHERE id = @Id AND (
        (status = 'open' AND (@InactiveSince::timestamptz IS NULL OR last_activity_at <= @InactiveSince))
        OR (status = 'aborted' AND multipart_cleanup_pending)
    )
    RETURNING *
),
removed AS (
    DELETE FROM app.upload_part WHERE upload_session_id IN (SELECT id FROM aborted)
    RETURNING 1
)
SELECT id, purpose, owner_member_id, owner_job_attempt_id, match_id, file_name, content_type, target_key, s3_upload_id,
       declared_size, part_size, part_count, status, result_id, created_at, last_activity_at
FROM aborted;
