SELECT an.id
FROM app.analysis an
WHERE an.workflow_instance_id IS NULL
  AND an.stage NOT IN ('completed', 'failed', 'withdrawn')
ORDER BY an.created_at, an.id
LIMIT 100;
