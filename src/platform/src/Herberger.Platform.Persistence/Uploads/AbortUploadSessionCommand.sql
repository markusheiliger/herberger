WITH aborted AS (
    UPDATE app.upload_session
    SET status = 'aborted', cleanup_pending = true,
        last_activity_at = CASE WHEN status = 'open' THEN @Now ELSE last_activity_at END
    WHERE id = @Id
      AND (cleanup_pending OR (status = 'open' AND (@InactiveSince IS NULL OR last_activity_at <= @InactiveSince)))
    RETURNING *
),
removed AS (
    DELETE FROM app.upload_part WHERE upload_session_id IN (SELECT id FROM aborted)
    RETURNING 1
)
SELECT id, purpose, owner_member_id, owner_job_attempt_id, match_id, file_name, content_type, target_key, s3_upload_id,
       declared_size, part_size, part_count, status, result_id, created_at, last_activity_at
FROM aborted;
