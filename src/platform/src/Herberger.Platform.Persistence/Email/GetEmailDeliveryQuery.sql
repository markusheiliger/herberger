SELECT id, template, recipient::text AS recipient, status, attempt_count, last_error, created_at, sent_at
FROM app.email_delivery
WHERE id = @Id;
