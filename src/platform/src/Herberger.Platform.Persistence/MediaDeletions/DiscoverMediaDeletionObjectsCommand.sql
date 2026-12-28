WITH operation AS (
    SELECT id, video_id, artifact_id, requested_at, discovery_after_artifact_id
    FROM app.media_deletion
    WHERE id = @Id AND discovering
    FOR UPDATE
),
artifacts AS (
    SELECT ar.id
    FROM operation d
    JOIN app.analysis an ON an.video_id = d.video_id
    JOIN app.artifact ar ON ar.analysis_id = an.id
    WHERE d.discovery_after_artifact_id IS NULL OR ar.id > d.discovery_after_artifact_id
    ORDER BY ar.id
    LIMIT @Limit
),
withdrawn AS (
    UPDATE app.artifact ar
    SET deleted_at = COALESCE(ar.deleted_at, d.requested_at),
        version = CASE WHEN ar.deleted_at IS NULL THEN ar.version + 1 ELSE ar.version END
    FROM artifacts a, operation d
    WHERE ar.id = a.id
    RETURNING ar.object_key
),
keys AS (
    SELECT v.source_key AS object_key FROM operation d JOIN app.video v ON v.id = d.video_id
    UNION
    SELECT v.playback_key FROM operation d JOIN app.video v ON v.id = d.video_id WHERE v.playback_key IS NOT NULL
    UNION
    SELECT ar.object_key FROM operation d JOIN app.artifact ar ON ar.id = d.artifact_id
    UNION
    SELECT object_key FROM withdrawn
),
added AS (
    INSERT INTO app.media_deletion_object (media_deletion_id, object_key)
    SELECT @Id, object_key FROM keys
    ON CONFLICT DO NOTHING
    RETURNING 1
)
UPDATE app.media_deletion d
SET discovering = (SELECT count(*) FROM artifacts) = @Limit,
    discovery_after_artifact_id = COALESCE((SELECT id FROM artifacts ORDER BY id DESC LIMIT 1), d.discovery_after_artifact_id),
    total_objects = d.total_objects + (SELECT count(*) FROM added),
    remaining_objects = d.remaining_objects + (SELECT count(*) FROM added)
FROM operation o
WHERE d.id = o.id;
