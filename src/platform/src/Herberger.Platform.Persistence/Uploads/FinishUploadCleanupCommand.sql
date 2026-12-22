UPDATE app.upload_session
SET cleanup_pending = false
WHERE id = @Id AND cleanup_pending;
