INSERT INTO app.job_attempt_rejection (attempt_id, error_type, count, first_at, last_at)
VALUES (@AttemptId, @ErrorType, 1, @Now, @Now)
ON CONFLICT (attempt_id, error_type) DO UPDATE
SET count = job_attempt_rejection.count + 1,
    first_at = least(job_attempt_rejection.first_at, EXCLUDED.first_at),
    last_at = greatest(job_attempt_rejection.last_at, EXCLUDED.last_at);
