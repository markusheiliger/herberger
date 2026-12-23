SELECT id
FROM app.upload_session
WHERE (cleanup_pending OR (status = 'open' AND last_activity_at <= @InactiveSince))
  AND (@AfterId::uuid IS NULL OR id > @AfterId)
ORDER BY id
LIMIT @Limit;
