WITH settled AS (
    UPDATE app.email_delivery
    SET status = 'sent', sending_until = NULL, sent_at = @Now, last_error = NULL,
        model = model - @SecretModelKeys::text[]
    WHERE id = @Id AND status = 'sending' AND sending_until = @SendingUntil
    RETURNING id
)
UPDATE app.email_retry_receipt r
SET status = 'sent'
FROM settled s
WHERE r.email_delivery_id = s.id AND r.status = 'queued';
