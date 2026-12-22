WITH created AS (
    INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
    VALUES (@Id, @AnalysisId, @JobAttemptId, @Kind, @ObjectKey, @ContentType, @SizeBytes, @Now)
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT id FROM app.artifact WHERE analysis_id = @AnalysisId AND kind = @Kind
LIMIT 1;
