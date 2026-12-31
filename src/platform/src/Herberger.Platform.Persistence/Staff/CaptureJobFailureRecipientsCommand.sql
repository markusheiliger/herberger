INSERT INTO app.job_failure_recipient (job_id, member_id, captured_at)
SELECT @JobId, id, @Now
FROM app.member
WHERE is_administrator AND status = 'active' AND notification_emails_enabled;
