SELECT id
FROM app.upload_session
WHERE status = 'open' AND last_activity_at <= @InactiveSince
ORDER BY last_activity_at
LIMIT 100;
