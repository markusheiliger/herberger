SELECT id, requested_at, discovering
FROM app.media_deletion
WHERE completed_at IS NULL
  AND (@AfterTime::timestamptz IS NULL OR (requested_at, id) > (@AfterTime, @AfterId::uuid))
ORDER BY requested_at, id
LIMIT @Limit;
