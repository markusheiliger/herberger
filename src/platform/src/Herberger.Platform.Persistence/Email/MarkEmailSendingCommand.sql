UPDATE app.email_delivery
SET status = 'sending', sending_until = @SendingUntil, next_attempt_at = NULL, attempt_count = attempt_count + 1
WHERE id = @Id AND status = 'queued';
