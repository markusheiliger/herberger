SELECT j.id
FROM app.job j
JOIN app.analysis an ON an.id = j.analysis_id
JOIN wfc."Workflow" w ON w."InstanceId"::text = an.workflow_instance_id
WHERE j.state IN ('succeeded', 'failed', 'withdrawn')
  AND w."Status" = 0
ORDER BY j.analysis_id, j.kind, j.id;
