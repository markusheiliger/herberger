UPDATE app.email_delivery
SET status = 'sent',
    attempt_count = attempt_count + 1,
    sent_at = @Now,
    next_attempt_at = NULL,
    last_error = NULL,
    model = model - @SecretModelKeys::text[]
WHERE id = @Id;
