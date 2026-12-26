SELECT t.id, t.name, t.archived_at, t.created_at, t.version, t.coach_assignment_version
FROM app.team t
WHERE (@AssignedMemberId::uuid IS NULL
       OR (t.archived_at IS NULL
           AND EXISTS (SELECT 1 FROM app.team_assignment s WHERE s.team_id = t.id AND s.member_id = @AssignedMemberId)))
  AND (@AfterCreatedAt::timestamptz IS NULL OR (t.created_at, t.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY t.created_at, t.id
LIMIT @Limit;
