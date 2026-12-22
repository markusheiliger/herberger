SELECT ar.id, ar.analysis_id, ar.job_attempt_id, ar.kind, ar.object_key, ar.content_type, ar.size_bytes, ar.created_at, ar.deleted_at, ar.version
FROM app.artifact ar
WHERE ar.analysis_id = ANY(@AnalysisIds) AND ar.deleted_at IS NULL
ORDER BY ar.created_at, ar.id;
