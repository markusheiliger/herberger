SELECT j.id
FROM app.analysis an
JOIN wfc."Workflow" w ON w."InstanceId"::text = an.workflow_instance_id
JOIN LATERAL (
    SELECT id, state
    FROM app.job
    WHERE analysis_id = an.id
    ORDER BY (kind = 'render') DESC
    LIMIT 1
) j ON TRUE
WHERE j.state IN ('succeeded', 'failed', 'withdrawn')
  AND w."Status" = 0
  AND (@After::uuid IS NULL OR j.id > @After)
ORDER BY j.id
LIMIT @Limit;
