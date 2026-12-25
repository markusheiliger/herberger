WITH operation AS MATERIALIZED (
    SELECT id FROM app.media_deletion WHERE discovering ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED
), candidates AS MATERIALIZED (
    (SELECT a.id, true AS artifact FROM app.artifact a
     WHERE a.cleanup_deletion_id = (SELECT id FROM operation)
     ORDER BY a.id LIMIT 25)
    UNION ALL
    (SELECT u.id, false AS artifact FROM app.upload_session u
     WHERE u.cleanup_deletion_id = (SELECT id FROM operation)
     ORDER BY u.id LIMIT 25)
    ORDER BY artifact DESC, id
    LIMIT 25
), artifacts AS (
    UPDATE app.artifact a SET cleanup_deletion_id = NULL
    FROM candidates c WHERE c.artifact AND a.id = c.id RETURNING a.object_key
), uploads AS (
    UPDATE app.upload_session u SET cleanup_deletion_id = NULL
    FROM candidates c WHERE NOT c.artifact AND u.id = c.id RETURNING u.target_key
), added AS (
    INSERT INTO app.media_deletion_object (deletion_id, object_key)
    SELECT (SELECT id FROM operation), keys.object_key
    FROM (SELECT object_key FROM artifacts UNION SELECT target_key FROM uploads) keys
    ON CONFLICT DO NOTHING
    RETURNING object_key
), queued AS (
    INSERT INTO app.media_cleanup (object_key, not_before)
    SELECT object_key, @now FROM added ORDER BY object_key
    ON CONFLICT (object_key) DO UPDATE SET object_key = excluded.object_key
), counts AS (
    SELECT (SELECT count(*) FROM candidates) AS found, (SELECT count(*) FROM added) AS added
)
UPDATE app.media_deletion d
SET total_objects = d.total_objects + counts.added,
    remaining_objects = d.remaining_objects + counts.added,
    discovering = counts.found = 25
FROM operation, counts WHERE d.id = operation.id;
