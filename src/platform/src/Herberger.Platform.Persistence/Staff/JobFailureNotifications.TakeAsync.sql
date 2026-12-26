SELECT job_id FROM app.job_failure_notification
ORDER BY job_id LIMIT 1 FOR UPDATE SKIP LOCKED
