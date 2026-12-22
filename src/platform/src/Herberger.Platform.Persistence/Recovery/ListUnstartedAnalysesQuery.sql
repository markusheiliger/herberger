SELECT an.id, w."InstanceId"::text AS existing_instance_id
FROM app.analysis an
LEFT JOIN wfc."Workflow" w ON w."Reference" = replace(an.id::text, '-', '')
WHERE an.workflow_instance_id IS NULL
  AND an.stage NOT IN ('completed', 'failed', 'withdrawn')
ORDER BY an.created_at, an.id;
