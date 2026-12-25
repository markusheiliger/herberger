UPDATE app.upload_session SET cleanup_due_at = @dueAt WHERE id = @id AND status = 'aborted'
