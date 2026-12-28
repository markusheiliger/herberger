SELECT id
FROM app.media_deletion
WHERE completed_at IS NULL AND (next_attempt_at IS NULL OR next_attempt_at <= @Now)
ORDER BY COALESCE(next_attempt_at, requested_at), id
LIMIT @Limit;
