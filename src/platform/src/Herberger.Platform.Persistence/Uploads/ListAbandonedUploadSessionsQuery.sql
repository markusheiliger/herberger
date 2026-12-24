SELECT id
FROM app.upload_session
WHERE (status = 'open' AND last_activity_at <= @InactiveSince) OR multipart_cleanup_pending
ORDER BY last_activity_at, id
LIMIT 100;
