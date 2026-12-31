SELECT a.id, a.job_id, a.attempt_number, a.manager_id, a.claimed_at, a.last_progress_at, a.progress_percent, a.ended_at, a.result,
       a.failure_reason, j.kind AS job_kind, j.analysis_id, a.trace_id, a.log_object_key
FROM app.job_attempt a
JOIN app.job j ON j.id = a.job_id
WHERE a.manager_id = @ManagerId
  AND (@AfterCreatedAt::timestamptz IS NULL OR (a.claimed_at, a.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY a.claimed_at, a.id
LIMIT @Limit;
