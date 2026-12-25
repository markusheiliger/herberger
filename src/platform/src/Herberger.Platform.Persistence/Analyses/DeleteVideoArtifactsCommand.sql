WITH deleted AS (
    UPDATE app.artifact ar
    SET deleted_at = @Now, version = ar.version + 1
    FROM app.analysis an
    WHERE an.id = ar.analysis_id AND an.video_id = @VideoId AND ar.deleted_at IS NULL
    RETURNING ar.object_key
)
SELECT object_key FROM deleted
UNION
SELECT ar.object_key
FROM app.artifact ar
JOIN app.analysis an ON an.id = ar.analysis_id
JOIN app.media_cleanup c ON c.object_key = ar.object_key
WHERE an.video_id = @VideoId AND ar.deleted_at IS NOT NULL
UNION
SELECT u.target_key
FROM app.analysis an
JOIN app.job j ON j.analysis_id = an.id
JOIN app.job_attempt a ON a.job_id = j.id
JOIN app.upload_session u ON u.owner_job_attempt_id = a.id
WHERE an.video_id = @VideoId AND u.purpose = 'artifact' AND u.status = 'completed';
