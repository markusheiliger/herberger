WITH renewed AS (
    UPDATE app.job_attempt
    SET first_progress_at = COALESCE(first_progress_at, @Now),
        last_progress_at = @Now,
        progress_percent = @Percent::smallint,
        progress_report_count = progress_report_count + 1
    WHERE id = @AttemptId AND ended_at IS NULL
      AND COALESCE(last_progress_at, claimed_at) > @Now - interval '5 minutes'
      AND EXISTS (SELECT 1 FROM app.staff_manager WHERE id = manager_id AND status = 'active' FOR SHARE)
      AND EXISTS (SELECT 1 FROM app.job WHERE id = job_id AND state = 'claimed')
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM renewed);
