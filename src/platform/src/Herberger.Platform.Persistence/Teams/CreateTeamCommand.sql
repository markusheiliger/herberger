INSERT INTO app.team (id, name, created_at)
VALUES (@Id, @Name, @CreatedAt)
ON CONFLICT DO NOTHING
RETURNING id;
