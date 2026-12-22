SELECT true
FROM app.analysis
WHERE id = @AnalysisId AND workflow_instance_id IS NULL
FOR NO KEY UPDATE;
