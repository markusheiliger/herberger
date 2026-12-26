WITH completed AS (
    UPDATE app.media_deletion_object SET pending = false
    WHERE object_key = @key AND pending RETURNING deletion_id
)
UPDATE app.media_deletion d SET remaining_objects = d.remaining_objects - 1
FROM completed c WHERE d.id = c.deletion_id;
DELETE FROM app.media_cleanup WHERE object_key = @key;
