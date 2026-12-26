SELECT id FROM app.analysis
WHERE workflow_instance_id IS NULL AND stage NOT IN ('completed', 'failed', 'withdrawn')
  AND id > @after
ORDER BY id
LIMIT @limit;
