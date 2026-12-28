WITH attempt AS (
    SELECT ja.id
    FROM app.job_attempt ja
    JOIN app.job j ON j.id = ja.job_id
    WHERE ja.id = @JobAttemptId AND j.analysis_id = @AnalysisId
), created AS (
    INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
    SELECT @Id, @AnalysisId, attempt.id, @Kind, @ObjectKey, @ContentType, @SizeBytes, @Now
    FROM attempt
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT ar.id FROM app.artifact ar CROSS JOIN attempt WHERE ar.analysis_id = @AnalysisId AND ar.kind = @Kind
LIMIT 1;
