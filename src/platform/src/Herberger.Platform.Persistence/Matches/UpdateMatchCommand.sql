UPDATE app.match
SET title = @Title, kickoff_at = @KickoffAt, notes = @Notes, version = version + 1
WHERE id = @Id AND version = @ExpectedVersion AND archived_at IS NULL
RETURNING version;
