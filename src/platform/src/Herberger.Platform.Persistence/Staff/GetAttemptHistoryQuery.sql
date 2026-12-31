SELECT trace_id, progress_report_count AS count, first_progress_at AS first_at,
       last_progress_at AS last_at, progress_percent AS last_percent
FROM app.job_attempt WHERE id = @AttemptId;

SELECT id, kind, occurred_at, detail::text AS detail
FROM app.job_attempt_event
WHERE attempt_id = @AttemptId AND id > @AfterId
ORDER BY id
LIMIT (@Limit + 1);

SELECT error_type, count, first_at, last_at
FROM app.job_attempt_rejection WHERE attempt_id = @AttemptId ORDER BY error_type;
