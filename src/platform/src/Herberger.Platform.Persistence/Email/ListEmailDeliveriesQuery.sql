SELECT id, template, recipient::text AS recipient, '{}' AS model, status, attempt_count, next_attempt_at,
       last_error, created_at, sent_at
FROM app.email_delivery
WHERE (@Status::text IS NULL OR status = @Status)
  AND (@DeliveryId::uuid IS NULL OR id = @DeliveryId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (created_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY created_at, id
LIMIT @Limit;
