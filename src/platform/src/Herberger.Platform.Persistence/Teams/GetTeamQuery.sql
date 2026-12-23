SELECT t.id, t.name, t.archived_at, t.created_at, t.version,
       EXISTS (SELECT 1 FROM app.team_assignment a WHERE a.team_id = t.id AND a.member_id = @MemberId::uuid) AS is_assigned
FROM app.team t
WHERE t.id = @Id;
