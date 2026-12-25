WITH attempt AS (
    SELECT a.id
    FROM app.job_attempt a
    JOIN app.job j ON j.id = a.job_id
    WHERE a.id = @JobAttemptId AND j.analysis_id = @AnalysisId
), created AS (
    INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
    SELECT @Id, @AnalysisId, attempt.id, @Kind, @ObjectKey, @ContentType, @SizeBytes, @Now
    FROM attempt
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT id FROM app.artifact WHERE analysis_id = @AnalysisId AND kind = @Kind AND EXISTS (SELECT 1 FROM attempt)
LIMIT 1;
