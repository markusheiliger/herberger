UPDATE app.job_attempt
SET ended_at = @Now, result = 'expired', failure_reason = @Reason
WHERE ended_at IS NULL AND COALESCE(last_progress_at, claimed_at) <= @Cutoff
RETURNING id AS attempt_id, job_id;
