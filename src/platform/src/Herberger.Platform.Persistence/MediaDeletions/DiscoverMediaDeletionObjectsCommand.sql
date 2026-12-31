WITH operation AS (
    SELECT video_id, artifact_id FROM app.media_deletion
    WHERE id = @Id AND discovering
    FOR UPDATE
), candidates AS (
    SELECT v.source_key AS object_key FROM operation d JOIN app.video v ON v.id = d.video_id
    UNION
    SELECT COALESCE(v.playback_key, 'media/' || replace(v.id::text, '-', '') || '/playback.mp4')
    FROM operation d JOIN app.video v ON v.id = d.video_id
    WHERE v.playback_key IS NOT NULL OR v.inspection_state = 'pending'
    UNION
    SELECT a.object_key
    FROM operation d
    JOIN app.analysis an ON an.video_id = d.video_id
    JOIN app.artifact a ON a.analysis_id = an.id
    UNION
    SELECT a.object_key FROM operation d JOIN app.artifact a ON a.id = d.artifact_id
    UNION
    SELECT ja.log_object_key
    FROM operation d JOIN app.analysis an ON an.video_id = d.video_id
    JOIN app.job j ON j.analysis_id = an.id
    JOIN app.job_attempt ja ON ja.job_id = j.id
    WHERE ja.log_object_key IS NOT NULL
), added AS (
    INSERT INTO app.media_deletion_object (media_deletion_id, object_key)
    SELECT @Id, c.object_key FROM candidates c
    WHERE NOT EXISTS (
        SELECT 1 FROM app.media_deletion_object o WHERE o.media_deletion_id = @Id AND o.object_key = c.object_key
    )
    ORDER BY c.object_key
    LIMIT @Limit
    ON CONFLICT DO NOTHING
    RETURNING 1
), counts AS (
    SELECT count(*)::integer AS added_count FROM added
)
UPDATE app.media_deletion d
SET discovering = added_count = @Limit,
    total_objects = total_objects + added_count,
    remaining_objects = remaining_objects + added_count
FROM counts
WHERE d.id = @Id AND d.discovering;
