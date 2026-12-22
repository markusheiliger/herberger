SELECT a.id, a.job_id, a.attempt_number, a.manager_id, a.claimed_at, a.last_progress_at, a.progress_percent, a.ended_at, a.result,
       a.failure_reason, a.outcome_payload::text AS outcome_payload, j.kind AS job_kind, j.analysis_id
FROM app.job_attempt a
JOIN app.job j ON j.id = a.job_id
WHERE a.job_id = @JobId AND a.result = 'succeeded';
