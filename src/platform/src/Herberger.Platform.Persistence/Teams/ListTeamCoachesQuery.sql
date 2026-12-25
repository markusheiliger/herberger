-- The revoke and reinvite commands bump the assigned team's version when this filter changes.
SELECT a.member_id AS "MemberId", m.display_name AS "DisplayName", a.assigned_at AS "AssignedAt"
FROM app.team_assignment a JOIN app.member m ON m.id = a.member_id
WHERE a.team_id = @TeamId AND m.status <> 'revoked'
  AND (@AfterCreatedAt::timestamptz IS NULL OR (a.assigned_at, a.member_id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY a.assigned_at, a.member_id
LIMIT @Limit;
