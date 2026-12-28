WITH page AS (
    SELECT job_id, member_id
    FROM app.job_failure_recipient
    WHERE enqueued_at IS NULL
    ORDER BY captured_at, job_id, member_id
    LIMIT @Limit
    FOR UPDATE SKIP LOCKED
), marked AS (
    UPDATE app.job_failure_recipient r SET enqueued_at = @Now
    FROM page p
    WHERE (r.job_id, r.member_id) = (p.job_id, p.member_id)
    RETURNING r.job_id, r.member_id
)
SELECT j.id AS job_id, j.analysis_id, j.kind AS job_kind, j.attempt_count, j.failure_reason, m.email::text AS email
FROM marked r
JOIN app.job j ON j.id = r.job_id
JOIN app.member m ON m.id = r.member_id;
