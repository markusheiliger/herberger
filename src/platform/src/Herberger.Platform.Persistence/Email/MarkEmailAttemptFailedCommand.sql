UPDATE app.email_delivery
SET attempt_count = attempt_count + 1,
    last_error = @Error,
    next_attempt_at = @NextAttemptAt,
    status = CASE WHEN @NextAttemptAt::timestamptz IS NULL THEN 'failed' ELSE 'queued' END
WHERE id = @Id AND status = 'queued' AND next_attempt_at = @LeaseUntil AND next_attempt_at > @Now;
