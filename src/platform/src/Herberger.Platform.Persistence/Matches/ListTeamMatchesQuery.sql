SELECT m.id, m.team_id, m.title, m.kickoff_at, m.notes, m.archived_at, m.created_at, m.version
FROM app.match m
JOIN app.team t ON t.id = m.team_id
WHERE m.team_id = @TeamId AND m.archived_at IS NULL AND t.archived_at IS NULL
  AND EXISTS (SELECT 1 FROM app.team_assignment a WHERE a.team_id = t.id AND a.member_id = @MemberId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (m.created_at, m.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY m.created_at, m.id
LIMIT @Limit;
