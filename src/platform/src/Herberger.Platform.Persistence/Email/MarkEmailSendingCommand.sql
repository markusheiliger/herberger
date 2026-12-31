UPDATE app.email_delivery
SET status = 'sending', attempt_count = attempt_count + 1, sending_until = @SendingUntil, next_attempt_at = NULL
WHERE id = @Id AND status = 'queued'
RETURNING id, template, recipient::text AS recipient, model::text AS model, status, attempt_count,
          sending_until, last_error, created_at;
