SELECT an.id, w."InstanceId"::text AS existing_instance_id
FROM app.analysis an
LEFT JOIN LATERAL (
    SELECT w."InstanceId"
    FROM wfc."Workflow" w
    WHERE w."WorkflowDefinitionId" = @DefinitionId
      AND w."Reference" = replace(an.id::text, '-', '')
    ORDER BY w."InstanceId"
    LIMIT 1
) w ON TRUE
WHERE an.workflow_instance_id IS NULL
  AND (an.stage NOT IN ('completed', 'failed', 'withdrawn') OR w."InstanceId" IS NOT NULL)
  AND (@After::uuid IS NULL OR an.id > @After)
  AND (@AnalysisId::uuid IS NULL OR an.id = @AnalysisId)
ORDER BY an.id
LIMIT @Limit;
