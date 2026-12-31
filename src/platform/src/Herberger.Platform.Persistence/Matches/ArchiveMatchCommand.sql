UPDATE app.match
SET archived_at = @Now, version = version + 1
WHERE id = @Id AND archived_at IS NULL AND version = @ExpectedVersion
RETURNING version;
