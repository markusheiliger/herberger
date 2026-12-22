UPDATE app.job_attempt
SET ended_at = @Now, result = @Result, failure_reason = @FailureReason, outcome_payload = @PayloadJson::jsonb
WHERE id = @AttemptId AND ended_at IS NULL
RETURNING id AS attempt_id, job_id;
