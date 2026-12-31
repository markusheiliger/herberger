WITH ended AS (
    UPDATE app.job_attempt
    SET ended_at = @Now, result = @Result, failure_reason = @FailureReason, outcome_payload = @PayloadJson::jsonb
    WHERE id = @AttemptId AND ended_at IS NULL
      AND COALESCE(last_progress_at, claimed_at) > @Now - interval '5 minutes'
      AND EXISTS (SELECT 1 FROM app.staff_manager WHERE id = manager_id AND status = 'active' FOR SHARE)
      AND EXISTS (SELECT 1 FROM app.job WHERE id = job_id AND state = 'claimed')
    RETURNING id AS attempt_id, job_id
), recorded AS (
    INSERT INTO app.job_attempt_event (attempt_id, kind, occurred_at, detail)
    SELECT attempt_id, 'outcome', @Now, jsonb_build_object('result', @Result::text, 'failureReason', @FailureReason::text)
    FROM ended
)
SELECT attempt_id, job_id FROM ended;
