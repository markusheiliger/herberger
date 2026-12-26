SELECT j.id
FROM app.job j
JOIN app.analysis an ON an.id = j.analysis_id
JOIN wfc."Workflow" w ON w."InstanceId"::text = an.workflow_instance_id
WHERE j.id > @after AND w."Status" = 0 AND w."WorkflowDefinitionId" = 'analysis'
  AND j.id = (w."Data"::jsonb->>'JobId')::uuid
  AND (j.state IN ('succeeded', 'failed') OR (j.state = 'available' AND j.attempt_count > 0))
  AND NOT EXISTS (
      SELECT 1 FROM wfc."Event" e
      WHERE e."EventKey" = replace(j.id::text, '-', '') AND e."EventName" = 'job-attempt-ended' AND NOT e."IsProcessed"
  )
ORDER BY j.id
LIMIT @limit;
