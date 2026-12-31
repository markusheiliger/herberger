WITH pending AS (
    SELECT r.job_id, r.member_id, m.email, j.kind, j.analysis_id, j.attempt_count, j.failure_reason
    FROM app.job_failure_recipient r
    JOIN app.member m ON m.id = r.member_id
    JOIN app.job j ON j.id = r.job_id
    WHERE r.enqueued_at IS NULL
    ORDER BY r.captured_at, r.job_id, r.member_id
    LIMIT @Limit
    FOR UPDATE OF r SKIP LOCKED
), queued AS (
    INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, next_attempt_at, created_at)
    SELECT gen_random_uuid(), 'job-failed', email, jsonb_build_object(
        'jobKind', kind, 'analysisId', analysis_id::text, 'attemptCount', attempt_count::text, 'failureReason', failure_reason),
        'queued', 0, @Now, @Now
    FROM pending
), marked AS (
    UPDATE app.job_failure_recipient r SET enqueued_at = @Now
    FROM pending p
    WHERE (r.job_id, r.member_id) = (p.job_id, p.member_id)
    RETURNING 1
)
SELECT count(*)::integer FROM marked;
