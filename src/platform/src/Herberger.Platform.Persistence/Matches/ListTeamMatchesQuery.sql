SELECT id, team_id, title, kickoff_at, notes, archived_at, created_at, version
FROM app.match
WHERE team_id = @TeamId AND archived_at IS NULL
  AND EXISTS (SELECT 1 FROM app.team t JOIN app.team_assignment a ON a.team_id = t.id
              WHERE t.id = @TeamId AND t.archived_at IS NULL AND a.member_id = @MemberId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (created_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY created_at, id
LIMIT @Limit;
