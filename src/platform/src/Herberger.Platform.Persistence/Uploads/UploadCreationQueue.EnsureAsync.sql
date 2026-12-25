INSERT INTO app.upload_creation (target_key, cleanup_due_at) VALUES (@key, @dueAt) ON CONFLICT DO NOTHING
