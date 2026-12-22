INSERT INTO app.object_deletion (object_key, queued_at)
SELECT key, @Now FROM unnest(@Keys::text[]) AS key
ON CONFLICT (object_key) DO NOTHING;
