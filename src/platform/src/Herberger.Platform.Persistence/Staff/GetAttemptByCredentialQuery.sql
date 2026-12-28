SELECT a.id, a.job_id, a.attempt_number, a.manager_id, a.claimed_at, a.last_progress_at, a.progress_percent, a.ended_at, a.result,
       a.failure_reason, a.outcome_payload::text AS outcome_payload, j.kind AS job_kind, j.analysis_id
FROM app.job_attempt a
JOIN app.job j ON j.id = a.job_id
JOIN app.staff_manager m ON m.id = a.manager_id
JOIN app.analysis an ON an.id = j.analysis_id
WHERE a.credential_hash = @CredentialHash AND m.status = 'active'
  AND ((an.stage <> 'withdrawn' AND j.state <> 'withdrawn') OR a.outcome_payload IS NOT NULL);
