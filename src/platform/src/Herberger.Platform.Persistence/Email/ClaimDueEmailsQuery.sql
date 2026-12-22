UPDATE app.email_delivery d
SET next_attempt_at = @LeaseUntil
WHERE d.id IN (
    SELECT id FROM app.email_delivery
    WHERE status = 'queued' AND next_attempt_at <= @Now
    ORDER BY next_attempt_at, id
    LIMIT @BatchSize
    FOR UPDATE SKIP LOCKED)
RETURNING d.id, d.template, d.recipient::text AS recipient, d.model::text AS model, d.status, d.attempt_count,
          d.next_attempt_at, d.last_error, d.created_at, d.sent_at;
