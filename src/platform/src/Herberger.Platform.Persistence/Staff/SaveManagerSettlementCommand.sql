UPDATE app.staff_manager
SET settlement_status = CASE
    WHEN @Failed THEN 'retrying'
    WHEN EXISTS (SELECT 1 FROM app.job_attempt WHERE manager_id = @ManagerId AND ended_at IS NULL) THEN 'pending'
    ELSE 'completed'
END
WHERE id = @ManagerId AND settlement_status IN ('pending', 'retrying');
