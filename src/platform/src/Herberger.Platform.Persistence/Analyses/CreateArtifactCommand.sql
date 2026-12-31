WITH owner AS (
    SELECT a.id
    FROM app.job_attempt a
    JOIN app.job j ON j.id = a.job_id
    WHERE a.id = @JobAttemptId AND j.analysis_id = @AnalysisId
), created AS (
    INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
    SELECT @Id, @AnalysisId, owner.id, @Kind, @ObjectKey, @ContentType, @SizeBytes, @Now
    FROM owner
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT ar.id FROM app.artifact ar WHERE ar.analysis_id = @AnalysisId AND ar.kind = @Kind AND EXISTS (SELECT 1 FROM owner)
LIMIT 1;
