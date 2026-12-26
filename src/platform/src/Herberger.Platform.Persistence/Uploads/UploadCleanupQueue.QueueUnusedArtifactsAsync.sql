WITH due AS (
    SELECT u.id, a.id IS NOT NULL AS published,
        ja.ended_at IS NOT NULL AND NOT (
            ja.result = 'succeeded' AND j.state <> 'withdrawn' AND n.stage <> 'withdrawn'
            AND COALESCE((ja.outcome_payload -> 'artifactUploadIds') ? u.id::text, false)
        ) AS unused
    FROM app.upload_session u
    JOIN app.job_attempt ja ON ja.id = u.owner_job_attempt_id
    JOIN app.job j ON j.id = ja.job_id
    JOIN app.analysis n ON n.id = j.analysis_id
    LEFT JOIN app.artifact a ON a.id = u.result_id
    WHERE u.status = 'completed' AND u.owner_job_attempt_id IS NOT NULL AND u.cleanup_due_at <= @now
    ORDER BY u.cleanup_due_at, u.id LIMIT @BatchSize FOR UPDATE OF u SKIP LOCKED
), classified AS (
    UPDATE app.upload_session u
    SET status = CASE WHEN due.unused AND NOT due.published THEN 'aborted' ELSE u.status END,
        result_id = CASE WHEN due.unused AND NOT due.published THEN NULL ELSE u.result_id END,
        cleanup_due_at = CASE WHEN due.published THEN NULL WHEN due.unused THEN @now ELSE @checkAgainAt END
    FROM due WHERE u.id = due.id
    RETURNING u.id, u.status
)
DELETE FROM app.upload_part p USING classified c WHERE p.upload_session_id = c.id AND c.status = 'aborted'
