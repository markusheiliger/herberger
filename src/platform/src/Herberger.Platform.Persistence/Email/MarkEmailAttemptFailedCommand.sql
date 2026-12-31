WITH settled AS (
    UPDATE app.email_delivery
    SET sending_until = NULL, last_error = @Error, next_attempt_at = @NextAttemptAt::timestamptz,
        status = CASE WHEN @NextAttemptAt::timestamptz IS NULL THEN 'failed' ELSE 'queued' END
    WHERE id = @Id AND status = 'sending' AND sending_until = @SendingUntil
    RETURNING id, status
)
UPDATE app.email_retry_receipt r
SET status = 'failed'
FROM settled s
WHERE r.email_delivery_id = s.id AND r.status = 'queued' AND s.status = 'failed';
