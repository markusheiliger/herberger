SELECT j.id
FROM (
    SELECT DISTINCT ON (analysis_id) id, analysis_id, state
    FROM app.job
    ORDER BY analysis_id, created_at DESC, id DESC
) j
JOIN app.analysis an ON an.id = j.analysis_id
JOIN wfc."Workflow" w ON w."InstanceId"::text = an.workflow_instance_id
WHERE j.state IN ('succeeded', 'failed', 'withdrawn')
  AND w."Status" = 0;
