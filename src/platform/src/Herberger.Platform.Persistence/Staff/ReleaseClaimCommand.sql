UPDATE app.job_attempt
SET ended_at = @Now, result = 'failed', failure_reason = @Reason
WHERE id = @AttemptId AND manager_id = @ManagerId AND ended_at IS NULL
  AND EXISTS (SELECT 1 FROM app.staff_manager m WHERE m.id = @ManagerId AND m.status = 'active' FOR SHARE)
RETURNING id AS attempt_id, job_id;
