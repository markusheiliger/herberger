WITH pending AS (
    INSERT INTO app.job_failure_notification (job_id) VALUES (@JobId)
    RETURNING job_id
)
INSERT INTO app.job_failure_recipient (job_id, member_id, email)
SELECT pending.job_id, member.id, member.email::text
FROM pending CROSS JOIN app.member AS member
WHERE member.is_administrator AND member.status = 'active' AND member.notification_emails_enabled
