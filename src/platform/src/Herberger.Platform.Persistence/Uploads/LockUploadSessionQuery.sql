SELECT status
FROM app.upload_session
WHERE id = @Id
FOR NO KEY UPDATE;
