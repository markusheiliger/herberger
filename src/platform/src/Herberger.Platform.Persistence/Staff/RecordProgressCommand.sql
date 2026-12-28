WITH renewed AS (
    UPDATE app.job_attempt
    SET last_progress_at = @Now, progress_percent = COALESCE(@Percent::smallint, progress_percent)
    WHERE id = @AttemptId AND ended_at IS NULL
      AND COALESCE(last_progress_at, claimed_at) > @Cutoff
      AND EXISTS (SELECT 1 FROM app.staff_manager m WHERE m.id = manager_id AND m.status = 'active' FOR SHARE)
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM renewed);
