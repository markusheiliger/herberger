INSERT INTO app.media_cleanup (object_key, not_before)
SELECT unnest(@keys), @now
ON CONFLICT (object_key) DO UPDATE SET object_key = excluded.object_key;
INSERT INTO app.media_deletion (id, total_objects, remaining_objects, discovering) VALUES (@id, @total, @total, @discovering);
INSERT INTO app.media_deletion_object (deletion_id, object_key) SELECT @id, unnest(@keys);
