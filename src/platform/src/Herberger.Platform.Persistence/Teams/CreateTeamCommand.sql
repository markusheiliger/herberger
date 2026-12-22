INSERT INTO app.team (id, name, created_at)
VALUES (@Id, @Name, @CreatedAt)
ON CONFLICT (lower(name)) WHERE archived_at IS NULL DO NOTHING
RETURNING id;
