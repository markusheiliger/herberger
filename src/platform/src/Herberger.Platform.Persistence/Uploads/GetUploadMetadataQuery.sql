SELECT purpose, owner_job_attempt_id, content_type, status
FROM app.upload_session
WHERE id = @Id;
