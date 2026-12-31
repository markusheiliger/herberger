SELECT t.id, t.name, t.archived_at, t.created_at, t.version,
       coalesce(array_agg(m.id ORDER BY m.id) FILTER (WHERE m.id IS NOT NULL), '{}') AS coach_ids
FROM app.team t
LEFT JOIN app.team_assignment a ON a.team_id = t.id
LEFT JOIN app.member m ON m.id = a.member_id AND m.status <> 'revoked'
WHERE (@AssignedMemberId::uuid IS NULL
       OR (t.archived_at IS NULL
           AND EXISTS (SELECT 1 FROM app.team_assignment s WHERE s.team_id = t.id AND s.member_id = @AssignedMemberId)))
  AND (@AfterCreatedAt::timestamptz IS NULL OR (t.created_at, t.id) > (@AfterCreatedAt, @AfterId::uuid))
GROUP BY t.id
ORDER BY t.created_at, t.id
LIMIT @Limit;
