SELECT id FROM app.email_delivery
WHERE status = 'queued' AND next_attempt_at <= @Now
ORDER BY next_attempt_at, id
LIMIT 1
FOR UPDATE SKIP LOCKED;
