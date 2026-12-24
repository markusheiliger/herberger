-- One video via analysis.video_id; the artifact branch adds at most one row via UNIQUE (analysis_id, kind).
SELECT v.id AS input_id, 'video' AS kind, v.playback_key AS object_key, 'video/mp4' AS content_type, NULL::bigint AS size_bytes
FROM app.job j
JOIN app.analysis an ON an.id = j.analysis_id
JOIN app.video v ON v.id = an.video_id
WHERE j.id = @JobId AND v.deleted_at IS NULL AND v.inspection_state = 'accepted' AND v.playback_key IS NOT NULL
UNION ALL
SELECT ar.id, ar.kind, ar.object_key, ar.content_type, ar.size_bytes
FROM app.job j
JOIN app.artifact ar ON ar.analysis_id = j.analysis_id
WHERE j.id = @JobId AND j.kind = 'render' AND ar.kind = 'detection-results' AND ar.deleted_at IS NULL;
