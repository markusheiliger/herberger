UPDATE app.team
SET archived_at = @Now, version = version + 1
WHERE id = @Id AND version = @ExpectedVersion AND archived_at IS NULL
RETURNING version;
