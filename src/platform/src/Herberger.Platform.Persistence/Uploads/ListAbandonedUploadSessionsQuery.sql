SELECT id
FROM app.upload_session
WHERE cleanup_pending OR (status = 'open' AND last_activity_at <= @InactiveSince)
ORDER BY last_activity_at, id
LIMIT 100;
