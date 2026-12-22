SELECT id, team_id, title, kickoff_at, notes, archived_at, created_at, version
FROM app.match
WHERE team_id = @TeamId AND archived_at IS NULL
  AND (@AfterCreatedAt::timestamptz IS NULL OR (created_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY created_at, id
LIMIT @Limit;
