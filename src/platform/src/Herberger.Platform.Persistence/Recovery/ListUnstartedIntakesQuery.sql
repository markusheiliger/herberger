SELECT v.id, v.created_at
FROM app.video v
WHERE v.inspection_state = 'pending'
  AND v.deleted_at IS NULL
  AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (v.created_at, v.id) > (@AfterCreatedAt, @AfterId::uuid))
  AND NOT EXISTS (
      SELECT 1
      FROM wfc."Workflow" w
      WHERE w."WorkflowDefinitionId" = @DefinitionId
        AND w."Reference" = replace(v.id::text, '-', ''))
ORDER BY v.created_at, v.id
LIMIT @Limit;
