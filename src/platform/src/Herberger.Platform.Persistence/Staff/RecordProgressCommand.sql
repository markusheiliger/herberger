WITH renewed AS (
    UPDATE app.job_attempt
    SET last_progress_at = @Now, progress_percent = COALESCE(@Percent::smallint, progress_percent)
    WHERE id = @AttemptId AND ended_at IS NULL
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM renewed);
