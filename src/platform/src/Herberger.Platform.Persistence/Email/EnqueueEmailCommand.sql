INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, next_attempt_at, created_at)
VALUES (@Id, @Template, @Recipient, @ModelJson::jsonb, 'queued', 0, @Now, @Now);
