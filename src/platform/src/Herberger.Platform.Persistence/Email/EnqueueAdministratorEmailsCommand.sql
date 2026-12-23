INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, next_attempt_at, created_at)
SELECT gen_random_uuid(), @Template, email, @ModelJson::jsonb, 'queued', 0, @Now, @Now
FROM app.member
WHERE is_administrator AND status = 'active' AND notification_emails_enabled;
