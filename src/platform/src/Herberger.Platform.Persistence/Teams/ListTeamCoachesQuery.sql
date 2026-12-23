SELECT a.member_id AS id, m.display_name, m.status, a.assigned_at
FROM app.team_assignment a
JOIN app.member m ON m.id = a.member_id
WHERE a.team_id = @TeamId
  AND (@AfterCreatedAt::timestamptz IS NULL OR (a.assigned_at, a.member_id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY a.assigned_at, a.member_id
LIMIT @Limit;
