SELECT m.id, m.email::text AS email, m.display_name, m.is_administrator, m.status,
       m.invited_at, m.activated_at, m.revoked_at, m.version
FROM app.team_assignment a
JOIN app.member m ON m.id = a.member_id
WHERE a.team_id = @TeamId
  AND m.status <> 'revoked'
  AND (@AfterCreatedAt::timestamptz IS NULL OR (m.invited_at, m.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY m.invited_at, m.id
LIMIT @Limit;
