SELECT "InstanceId"::text FROM wfc."Workflow"
WHERE "WorkflowDefinitionId" = 'analysis' AND "Reference" = @reference
ORDER BY "CreateTime", "InstanceId" LIMIT 1
