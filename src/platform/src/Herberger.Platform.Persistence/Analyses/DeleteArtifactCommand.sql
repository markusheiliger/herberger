UPDATE app.artifact ar
SET deleted_at = @Now, version = ar.version + 1
WHERE ar.id = @Id AND ar.deleted_at IS NULL AND ar.version = @ExpectedVersion
RETURNING ar.id, ar.analysis_id, ar.job_attempt_id, ar.kind, ar.object_key, ar.content_type, ar.size_bytes, ar.created_at, ar.deleted_at, ar.version;
