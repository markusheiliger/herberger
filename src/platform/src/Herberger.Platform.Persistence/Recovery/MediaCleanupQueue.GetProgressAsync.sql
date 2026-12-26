SELECT id, total_objects AS TotalObjects, remaining_objects AS RemainingObjects,
    EXISTS (
        SELECT 1 FROM app.media_deletion_object o JOIN app.media_cleanup c USING (object_key)
        WHERE o.deletion_id = d.id AND o.pending AND c.retrying
    ) AS Retrying, discovering AS Discovering
FROM app.media_deletion d WHERE id = @id
