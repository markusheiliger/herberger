SELECT id FROM app.video WHERE inspection_state = 'pending' AND deleted_at IS NULL
  AND intake_workflow_id IS NULL AND intake_not_before <= @now
ORDER BY intake_not_before, created_at, id LIMIT 10 FOR UPDATE SKIP LOCKED
