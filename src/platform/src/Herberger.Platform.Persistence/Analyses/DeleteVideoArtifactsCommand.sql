WITH deleted AS (
    UPDATE app.artifact ar
    SET deleted_at = @Now, version = ar.version + 1
    FROM app.analysis an
    WHERE an.id = ar.analysis_id AND an.video_id = @VideoId AND ar.deleted_at IS NULL
    RETURNING ar.object_key
)
INSERT INTO app.object_deletion (object_key, queued_at)
SELECT object_key, @Now FROM deleted
UNION ALL
SELECT u.target_key, @Now
FROM app.analysis an
JOIN app.job j ON j.analysis_id = an.id
JOIN app.job_attempt a ON a.job_id = j.id
JOIN app.upload_session u ON u.owner_job_attempt_id = a.id
WHERE an.video_id = @VideoId AND u.purpose = 'artifact' AND u.status = 'completed'
ON CONFLICT (object_key) DO NOTHING;
