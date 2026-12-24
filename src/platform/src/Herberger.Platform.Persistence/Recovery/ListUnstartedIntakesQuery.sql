SELECT v.id
FROM app.video v
WHERE v.deleted_at IS NULL AND v.inspection_state = 'pending'
  AND EXISTS (SELECT 1 FROM app.upload_session u WHERE u.result_id = v.id AND u.purpose = 'video' AND u.status = 'completed')
  AND NOT EXISTS (
    SELECT 1 FROM wfc."Workflow" w
    WHERE w."WorkflowDefinitionId" = @workflow AND w."Reference" = replace(v.id::text, '-', '')
  )
ORDER BY v.intake_start_order, v.created_at, v.id
LIMIT 100;
