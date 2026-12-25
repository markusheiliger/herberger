SELECT t.id, t.name, t.archived_at, t.created_at, t.version
FROM app.team t
WHERE t.id = @Id;
