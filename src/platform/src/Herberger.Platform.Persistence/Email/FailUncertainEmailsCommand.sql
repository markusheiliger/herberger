WITH settled AS (
    UPDATE app.email_delivery
    SET status = 'failed', last_error = @Error, sending_until = NULL
    WHERE status = 'sending' AND sending_until <= @Now
    RETURNING id
)
UPDATE app.email_retry_receipt r
SET status = 'failed'
FROM settled s
WHERE r.email_delivery_id = s.id AND r.status = 'queued';
