WITH operation AS (
    SELECT id FROM app.media_deletion WHERE id = @Id AND completed_at IS NULL FOR UPDATE
),
confirmed AS (
    UPDATE app.media_deletion_object o
    SET removed_at = @Now
    FROM operation d
    WHERE o.media_deletion_id = d.id AND o.object_key = @Key AND o.removed_at IS NULL
    RETURNING o.media_deletion_id
)
UPDATE app.media_deletion d
SET remaining_objects = d.remaining_objects - 1, status = 'pending', next_attempt_at = NULL
FROM confirmed c
WHERE d.id = c.media_deletion_id;
