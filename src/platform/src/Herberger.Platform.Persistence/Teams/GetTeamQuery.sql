SELECT t.id, t.name, t.archived_at, t.created_at, t.version, t.coach_assignment_version
FROM app.team t
WHERE t.id = @Id;
