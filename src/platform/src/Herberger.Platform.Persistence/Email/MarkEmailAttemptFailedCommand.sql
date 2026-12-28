WITH finished AS (
    UPDATE app.email_delivery
    SET last_error = @Error, next_attempt_at = @NextAttemptAt, sending_until = NULL,
        status = CASE WHEN @NextAttemptAt::timestamptz IS NULL THEN 'failed' ELSE 'queued' END
    WHERE id = @Id AND status = 'sending'
    RETURNING id, status
)
UPDATE app.email_retry_receipt r
SET status = 'failed'
FROM finished
WHERE r.email_delivery_id = finished.id AND r.status = 'queued' AND finished.status = 'failed';
