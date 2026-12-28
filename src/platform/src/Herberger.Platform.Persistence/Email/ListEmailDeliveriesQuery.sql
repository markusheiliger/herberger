SELECT id, template, recipient::text AS recipient, '{}' AS model,
       CASE WHEN status = 'sending' THEN 'queued' ELSE status END AS status, attempt_count, next_attempt_at,
       last_error, created_at, sent_at
FROM app.email_delivery
WHERE (@DeliveryId::uuid IS NULL OR id = @DeliveryId)
  AND (@Status::text IS NULL OR status = @Status OR (@Status = 'queued' AND status = 'sending'))
  AND (@AfterCreatedAt::timestamptz IS NULL OR (created_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY created_at, id
LIMIT @Limit;
