SELECT v.id
FROM app.video v
WHERE v.inspection_state = 'pending'
  AND v.deleted_at IS NULL
  AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
  AND NOT EXISTS (
      SELECT 1
      FROM wfc."Workflow" w
      WHERE w."WorkflowDefinitionId" = @DefinitionId
        AND w."Reference" = replace(v.id::text, '-', ''))
ORDER BY v.created_at, v.id;
