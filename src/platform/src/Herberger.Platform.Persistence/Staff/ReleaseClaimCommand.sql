UPDATE app.job_attempt
SET ended_at = @Now, result = 'failed', failure_reason = @Reason
WHERE id = @AttemptId AND manager_id = @ManagerId AND ended_at IS NULL
  AND COALESCE(last_progress_at, claimed_at) > @NotExpiredAfter
RETURNING id AS attempt_id, job_id;
