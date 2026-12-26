SELECT object_key FROM app.media_cleanup
WHERE not_before <= @now ORDER BY not_before, object_key
LIMIT 25 FOR UPDATE SKIP LOCKED
