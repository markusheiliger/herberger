SELECT true FROM app.job_attempt
WHERE id = @AttemptId AND manager_id = @ManagerId AND ended_at IS NULL
FOR UPDATE;
