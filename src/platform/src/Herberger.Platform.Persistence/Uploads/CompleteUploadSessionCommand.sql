WITH completed AS (
    UPDATE app.upload_session
    SET status = 'completed', result_id = @ResultId, last_activity_at = @Now
    WHERE id = @Id AND status = 'open'
      AND (owner_job_attempt_id IS NULL OR EXISTS (
          SELECT 1 FROM app.job_attempt a
          JOIN app.staff_manager m ON m.id = a.manager_id
          WHERE a.id = owner_job_attempt_id AND a.ended_at IS NULL AND m.status = 'active'
            AND COALESCE(a.last_progress_at, a.claimed_at) > @Now - interval '5 minutes'
          FOR NO KEY UPDATE OF a FOR SHARE OF m
      ))
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM completed);
