SELECT true FROM app.analysis
WHERE id = @id AND workflow_instance_id IS NULL AND stage NOT IN ('completed', 'failed', 'withdrawn')
FOR NO KEY UPDATE
