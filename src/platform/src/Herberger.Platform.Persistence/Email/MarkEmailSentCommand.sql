WITH sent AS (
    UPDATE app.email_delivery
    SET status = 'sent', sent_at = @Now, sending_until = NULL, last_error = NULL,
        model = model - @SecretModelKeys::text[]
    WHERE id = @Id AND status = 'sending'
    RETURNING id
)
UPDATE app.email_retry_receipt r
SET status = 'sent'
FROM sent
WHERE r.email_delivery_id = sent.id AND r.status = 'queued';
