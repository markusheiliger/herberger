SELECT true
FROM app.analysis n
WHERE n.id = (
    SELECT j.analysis_id
    FROM app.job j
    WHERE j.id = COALESCE(@JobId, (
        SELECT a.job_id FROM app.job_attempt a
        WHERE a.id = @AttemptId AND a.manager_id = @ManagerId AND a.ended_at IS NULL
    ))
)
FOR NO KEY UPDATE;
