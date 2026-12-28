UPDATE app.job_attempt
SET ended_at = @Now, result = 'expired', failure_reason = @Reason
WHERE ended_at IS NULL AND COALESCE(last_progress_at, claimed_at) <= @Cutoff
  AND EXISTS (SELECT 1 FROM app.staff_manager m WHERE m.id = manager_id AND m.status = 'active')
RETURNING id AS attempt_id, job_id;
