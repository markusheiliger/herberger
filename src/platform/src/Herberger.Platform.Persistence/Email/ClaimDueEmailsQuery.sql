SELECT id, template, recipient::text AS recipient, model::text AS model, status, attempt_count,
       next_attempt_at, last_error, created_at, sent_at
FROM app.email_delivery
WHERE status = 'queued' AND next_attempt_at <= @Now
ORDER BY next_attempt_at, id
LIMIT 1
FOR UPDATE SKIP LOCKED;
