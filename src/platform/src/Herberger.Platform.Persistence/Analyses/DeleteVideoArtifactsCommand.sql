UPDATE app.artifact ar
SET deleted_at = @Now, version = ar.version + 1
FROM app.analysis an
WHERE an.id = ar.analysis_id AND an.video_id = @VideoId AND ar.deleted_at IS NULL
RETURNING ar.object_key;
