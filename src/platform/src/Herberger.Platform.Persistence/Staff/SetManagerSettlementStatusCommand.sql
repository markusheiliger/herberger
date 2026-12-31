UPDATE app.staff_manager
SET settlement_status = @Status
WHERE id = @Id AND settlement_status IN ('pending', 'retrying')
  AND (@Status <> 'completed'
       OR NOT EXISTS (SELECT 1 FROM app.job_attempt WHERE manager_id = @Id AND ended_at IS NULL));
