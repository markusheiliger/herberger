SELECT member_id AS id, email FROM app.job_failure_recipient
WHERE job_id = @JobId
ORDER BY member_id LIMIT @BatchSize
