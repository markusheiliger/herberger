UPDATE app.artifact ar
SET cleanup_deletion_id = @DeletionId,
    deleted_at = COALESCE(ar.deleted_at, @Now),
    version = ar.version + CASE WHEN ar.deleted_at IS NULL THEN 1 ELSE 0 END
FROM app.analysis an
WHERE an.id = ar.analysis_id AND an.video_id = @VideoId;

UPDATE app.upload_session u
SET cleanup_deletion_id = @DeletionId
FROM app.analysis an
JOIN app.job j ON j.analysis_id = an.id
JOIN app.job_attempt a ON a.job_id = j.id
WHERE an.video_id = @VideoId AND u.owner_job_attempt_id = a.id
    AND u.purpose = 'artifact' AND u.status = 'completed';
